using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The Metal textures and buffers behind a graph's resources. Metal tracks hazards between the encoders of a queue
/// itself, so one texture per resource serves every frame, and the Execute layer's barriers and aliasing plan are not
/// used (every transient is its own allocation, as on WebGPU). The CPU-written buffers are the exception: each
/// <see cref="ResourceKind.Constants"/> and <see cref="ResourceKind.Storage"/> buffer has a copy per frame slot, since the
/// CPU writes them directly while the GPU may still read last frame's.
/// <para>
/// The backbuffer is the layer's drawable, a different texture each frame: <see cref="SetBackbuffer"/> names it before
/// the frame records.
/// </para>
/// </summary>
internal sealed class MetalTransientResources : IDisposable
{
	internal struct ResourceTexture
	{
		public MtlTexture Texture;
		public Mtl.PixelFormat Format;
		public int Width;
		public int Height;
		public int Samples;
		public bool IsBackbuffer;
		public bool SwapchainSized;
		public bool IsCube;
		public Mtl.TextureUsage Usage;

		// A multisampled colour target a pass samples is resolved into this single-sample texture as its pass ends, and a
		// sampler reads that one. Zero otherwise.
		public MtlTexture ResolveTexture;
		public readonly bool Resolves => ResolveTexture.Handle != 0;
	}

	private readonly MtlDevice _device;
	private readonly RenderGraph _graph;
	private readonly HistorySwap _histories;
	private readonly int _slots;
	private readonly ResourceTexture[] _textures;
	private readonly MtlBuffer[][] _buffers; // [resource id][frame slot]; empty for a resource that is not a buffer
	private int _swapWidth;
	private int _swapHeight;

	public MetalTransientResources(MtlDevice device, RenderGraph graph, BarrierPlan barriers, HistorySwap histories, Mtl.PixelFormat backbufferFormat,
		int swapWidth, int swapHeight, int frameSlots)
	{
		_device = device;
		_graph = graph;
		_histories = histories;
		_slots = frameSlots;
		_swapWidth = swapWidth;
		_swapHeight = swapHeight;
		_textures = new ResourceTexture[graph.Resources.Length];
		_buffers = new MtlBuffer[graph.Resources.Length][];

		foreach (var resource in graph.Resources)
		{
			_buffers[resource.Id] = [];
			ref var tex = ref _textures[resource.Id];
			switch (resource.Kind)
			{
				case ResourceKind.Backbuffer:
					tex.IsBackbuffer = true;
					tex.SwapchainSized = true;
					tex.Format = backbufferFormat;
					tex.Samples = 1;
					(tex.Width, tex.Height) = (swapWidth, swapHeight);
					break;
				case ResourceKind.Color or ResourceKind.Depth or ResourceKind.Persistent:
					tex.Format = MetalFormatMapping.ToMetal(resource.Format);
					tex.SwapchainSized = resource.Domain.IsBackbuffer || resource.Domain.RelativeScale > 0f;
					tex.Usage = UnionUsage(barriers, resource.Id) | UnionUsage(barriers, histories.Other(resource.Id));
					CreateTexture(resource, ref tex);
					break;
				case ResourceKind.Constants or ResourceKind.Storage:
					_buffers[resource.Id] = CreateBuffers(resource, _slots, resource.ByteSize);
					break;
				case ResourceKind.Buffer:
					// Written by the GPU and read by it, every frame in order, so one buffer serves them all.
					_buffers[resource.Id] = CreateBuffers(resource, 1, resource.ByteSize);
					break;
			}
		}
	}

	// The usage a texture needs for every state the plan takes it through.
	private static Mtl.TextureUsage UnionUsage(BarrierPlan plan, int resourceId)
	{
		var usage = Mtl.TextureUsage.Unknown;
		foreach (var pass in plan.Passes)
		{
			foreach (var transition in pass.Transitions)
				if (transition.Resource.Id == resourceId)
					usage |= UsageOf(transition.To);
			foreach (var attachment in pass.Attachments)
				if (attachment.Resource.Id == resourceId)
					usage |= UsageOf(attachment.State);
		}
		return usage;
	}

	private static Mtl.TextureUsage UsageOf(ResourceState state) => state switch
	{
		ResourceState.ColorAttachment or ResourceState.DepthAttachment or ResourceState.DepthReadOnly or ResourceState.Present => Mtl.TextureUsage.RenderTarget,
		ResourceState.ShaderRead => Mtl.TextureUsage.ShaderRead,
		ResourceState.Storage => Mtl.TextureUsage.ShaderRead | Mtl.TextureUsage.ShaderWrite,
		_ => Mtl.TextureUsage.Unknown,
	};

	private void CreateTexture(ResourceHandle resource, ref ResourceTexture tex)
	{
		var (w, h) = resource.Resolve(_swapWidth, _swapHeight);
		tex.Width = w;
		tex.Height = h;
		tex.IsCube = resource.IsCube;
		tex.Samples = resource.Kind == ResourceKind.Persistent ? 1 : resource.Domain.Samples;
		var sampled = (tex.Usage & Mtl.TextureUsage.ShaderRead) != 0;
		var resolves = tex.Samples > 1 && sampled;
		if (resolves && resource.Kind == ResourceKind.Depth)
			throw new MetalException($"'{resource.Name}' is a multisampled depth target and a pass samples it; only a multisampled colour target is resolved for sampling.");

		var usage = tex.Usage == Mtl.TextureUsage.Unknown ? Mtl.TextureUsage.ShaderRead : tex.Usage;
		if (resolves)
			usage = Mtl.TextureUsage.RenderTarget;
		var type = tex.IsCube ? Mtl.TextureType.TypeCube : tex.Samples > 1 ? Mtl.TextureType.Type2DMultisample : Mtl.TextureType.Type2D;
		var descriptor = MtlTextureDescriptor.Create(type, tex.Format, w, h, usage, Mtl.StorageMode.Private);
		descriptor.SetSampleCount(tex.IsCube ? 1 : tex.Samples);
		tex.Texture = _device.NewTexture(descriptor);
		descriptor.Release();
		ObjC.SetLabel(tex.Texture.Handle, resource.Name);
		if (!resolves)
			return;

		var resolveDescriptor = MtlTextureDescriptor.Create(Mtl.TextureType.Type2D, tex.Format, w, h, Mtl.TextureUsage.RenderTarget | Mtl.TextureUsage.ShaderRead, Mtl.StorageMode.Private);
		tex.ResolveTexture = _device.NewTexture(resolveDescriptor);
		resolveDescriptor.Release();
		ObjC.SetLabel(tex.ResolveTexture.Handle, resource.Name + ".resolve");
	}

	private MtlBuffer[] CreateBuffers(ResourceHandle resource, int count, int byteSize)
	{
		var buffers = new MtlBuffer[count];
		for (var i = 0; i < count; i++)
		{
			buffers[i] = _device.NewBuffer(byteSize, Mtl.ResourceOptions.StorageModeShared);
			ObjC.SetLabel(buffers[i].Handle, resource.Name);
		}
		return buffers;
	}

	/// <summary>The texture a resource's handle names this frame: for a history's handle, either of its two.</summary>
	public ref ResourceTexture Texture(int id) => ref _textures[_histories.Image(id)];

	/// <summary>The texture a shader samples: the resolve's, for a multisampled target, else the texture itself.</summary>
	public nint SampledTexture(int id)
	{
		ref var tex = ref Texture(id);
		return tex.Resolves ? tex.ResolveTexture.Handle : tex.Texture.Handle;
	}

	/// <summary>Name this frame's drawable texture as the backbuffer's.</summary>
	public void SetBackbuffer(nint drawableTexture)
	{
		foreach (ref var tex in _textures.AsSpan())
			if (tex.IsBackbuffer)
				tex.Texture = new MtlTexture(drawableTexture);
	}

	/// <summary>The buffer behind a Constants, Storage or Buffer resource for frame slot <paramref name="slot"/>, or
	/// zero for a resource that is none of those.</summary>
	public nint Buffer(int id, int slot)
	{
		var copies = _buffers[id];
		return copies.Length == 0 ? 0 : copies[copies.Length == 1 ? 0 : slot].Handle;
	}

	/// <summary>Write a CPU-written buffer's copy for frame slot <paramref name="slot"/>.</summary>
	public void Write(int id, int slot, ReadOnlySpan<byte> bytes)
	{
		var copies = _buffers[id];
		if (copies.Length == 0 || bytes.IsEmpty)
			return;
		var buffer = copies[copies.Length == 1 ? 0 : slot];
		if (bytes.Length > buffer.Length)
			throw new MetalException($"'{_graph.Resources[id].Name}' is {buffer.Length} bytes on the GPU; {bytes.Length} were written.");
		buffer.Write(bytes);
	}

	/// <summary>Make a growable storage resource's buffers <paramref name="newByteSize"/> bytes. Frames in flight hold
	/// their own references to the old ones.</summary>
	public void GrowStorage(int id, int newByteSize)
	{
		var resource = _graph.Resources[id];
		var count = _buffers[id].Length;
		foreach (var buffer in _buffers[id])
			buffer.Release();
		_buffers[id] = CreateBuffers(resource, count, newByteSize);
	}

	/// <summary>Make the swapchain-sized textures again at the new size; fixed-size resources stay.</summary>
	public void Resize(int swapWidth, int swapHeight)
	{
		_swapWidth = swapWidth;
		_swapHeight = swapHeight;
		foreach (var resource in _graph.Resources)
		{
			ref var tex = ref _textures[resource.Id];
			if (tex.IsBackbuffer)
			{
				(tex.Width, tex.Height) = (swapWidth, swapHeight);
				continue;
			}
			if (!tex.SwapchainSized || tex.Texture.Handle == 0)
				continue;
			ReleaseTextures(ref tex);
			CreateTexture(resource, ref tex);
		}
	}

	private static void ReleaseTextures(ref ResourceTexture tex)
	{
		tex.Texture.Release();
		tex.ResolveTexture.Release();
		tex.Texture = default;
		tex.ResolveTexture = default;
	}

	public void Dispose()
	{
		foreach (ref var tex in _textures.AsSpan())
			if (!tex.IsBackbuffer)
				ReleaseTextures(ref tex);
		foreach (var copies in _buffers)
			foreach (var buffer in copies)
				buffer.Release();
	}
}
