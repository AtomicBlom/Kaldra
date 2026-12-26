using System.Runtime.Versioning;

using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.WebGPU;

/// <summary>
/// The GPU textures and buffers backing a graph's resources. Unlike the native backends there is no
/// per-frame-slot multi-buffering: successive <c>queue.submit</c> calls execute in order and WebGPU inserts
/// the cross-submit synchronisation itself, so one physical texture/buffer per resource is race-free. The
/// Execute layer's <see cref="AliasPlan"/> is ignored — WebGPU exposes no memory aliasing, so every transient
/// is allocated independently (the plan's only cost here is peak VRAM, deliberately traded for portability).
/// <para>
/// WebGPU requires every usage a resource will ever have declared at creation, so each texture/buffer's usage
/// mask is the union of all states it takes across the whole <see cref="BarrierPlan"/> (see
/// <see cref="WebGpuStateMapping"/>). The backbuffer is not owned here: it resolves to the sentinel view handle
/// (<see cref="WebGpuHandleAllocator.BackbufferView"/>), which the JS shim maps to the canvas's current texture.
/// </para>
/// </summary>
[SupportedOSPlatform("browser")]
internal sealed class WebGpuTransientResources : IDisposable
{
	internal struct ResourceTexture
	{
		public int ViewHandle;   // BackbufferView sentinel for the swapchain target
		public int TextureHandle; // -1 for the backbuffer (JS owns it)
		public Format Format;
		public int Width;
		public int Height;
		public bool IsBackbuffer;
		public bool SwapchainSized;
		public int Usage;

		// A cube target is one texture of six layers: ViewHandle is the cube view a shader samples by direction, and
		// each face has a 2D view of its own layer for a render pass to draw into (one per CubeFace). Null otherwise.
		public int[]? FaceViews;

		// A multisampled colour target that a pass samples is resolved into a single-sample texture of its own where
		// the graph takes it from being drawn to being sampled (WebGpuEngine.EmitTransitions); a sampler reads that one
		public int ResolveTexture;
		public int ResolveView;
		public readonly bool Resolves => ResolveView >= 0;
	}

	private readonly WebGpuHandleAllocator _handles;
	private readonly RenderGraph _graph;
	private readonly HistorySwap _histories; // which image each history handle names this frame; the engine trades them
	private readonly Format _backbufferFormat;
	private readonly ResourceTexture[] _textures; // indexed by ResourceHandle.Id (-1 handles for non-image kinds)
	private readonly int[] _buffers;              // indexed by ResourceHandle.Id, -1 for non-buffer kinds
	private int _swapWidth;
	private int _swapHeight;

	public WebGpuTransientResources(WebGpuHandleAllocator handles, RenderGraph graph, BarrierPlan barriers, HistorySwap histories, Format backbufferFormat, int swapWidth, int swapHeight)
	{
		_handles = handles;
		_graph = graph;
		_histories = histories;
		_backbufferFormat = backbufferFormat;
		_swapWidth = swapWidth;
		_swapHeight = swapHeight;
		_textures = new ResourceTexture[graph.Resources.Length];
		_buffers = new int[graph.Resources.Length];
		Array.Fill(_buffers, -1);

		var readback = graph.ReadbackTargets.Select(r => r.Id).ToHashSet();
		foreach (var resource in graph.Resources)
			InitResource(resource, barriers, _histories.UsedAs(readback, resource.Id));
	}

	private void InitResource(ResourceHandle resource, BarrierPlan barriers, bool isReadback)
	{
		ref var tex = ref _textures[resource.Id];
		tex.TextureHandle = -1;
		tex.ViewHandle = -1;
		tex.ResolveTexture = -1;
		tex.ResolveView = -1;

		switch (resource.Kind)
		{
			case ResourceKind.Backbuffer:
				tex.IsBackbuffer = true;
				tex.SwapchainSized = true;
				tex.ViewHandle = WebGpuHandleAllocator.BackbufferView;
				// The graph declares the backbuffer as sRGB RGBA, but the canvas is rendered through its own sRGB
				// view (usually BGRA) — a pipeline writing the backbuffer must bake against that view's format.
				tex.Format = _backbufferFormat;
				(tex.Width, tex.Height) = (_swapWidth, _swapHeight);
				return;

			case ResourceKind.Color or ResourceKind.Depth or ResourceKind.Persistent:
				tex.Format = resource.Format;
				tex.SwapchainSized = resource.Domain.IsBackbuffer || resource.Domain.RelativeScale > 0f;
				// Either image of a history is used as both its handles are; for any other resource the two are one
				tex.Usage = WebGpuStateMapping.UnionTextureUsage(barriers, resource.Id, copySource: isReadback)
					| WebGpuStateMapping.UnionTextureUsage(barriers, _histories.Other(resource.Id), copySource: false);
				CreateTexture(resource, ref tex);
				return;

			case ResourceKind.Constants:
				_buffers[resource.Id] = CreateBuffer(resource.ByteSize,
					WebGpuStateMapping.BufferUniform | WebGpuStateMapping.BufferCopyDst, resource.Name);
				return;

			case ResourceKind.Storage:
				_buffers[resource.Id] = CreateBuffer(resource.ByteSize,
					WebGpuStateMapping.BufferStorage | WebGpuStateMapping.BufferCopyDst, resource.Name);
				return;

			case ResourceKind.Buffer:
				// GPU-written storage that is also drawn as vertices (the particle path) or read as draw arguments
				// (the indirect path). WebGPU fixes a buffer's usage at creation and a graph buffer can take either
				// role, so it carries both — the alternative is knowing every use before the resource exists. One buffer
				// serves every frame, as WebGPU orders queue work itself, and WebGPU zeroes a new buffer, so a persistent
				// buffer (ResourceHandle.Persists) needs nothing a transient one doesn't; a resize leaves buffers alone.
				_buffers[resource.Id] = CreateBuffer(resource.ByteSize,
					WebGpuStateMapping.BufferStorage | WebGpuStateMapping.BufferVertex | WebGpuStateMapping.BufferIndirect | WebGpuStateMapping.BufferCopyDst, resource.Name);
				return;
		}
	}

	private void CreateTexture(ResourceHandle resource, ref ResourceTexture tex)
	{
		if (resource.IsCube)
		{
			CreateCubeTexture(resource, ref tex);
			return;
		}

		var (w, h) = resource.Resolve(_swapWidth, _swapHeight);
		tex.Width = w;
		tex.Height = h;
		tex.TextureHandle = _handles.Allocate(WebGpuHandleAllocator.Textures);
		var formatId = WebGpuFormatMapping.ToWebGpu(resource.Format);
		var samples = resource.Kind == ResourceKind.Persistent ? 1 : resource.Domain.Samples;
		var resolves = samples > 1 && (tex.Usage & WebGpuStateMapping.TextureBinding) != 0;
		if (resolves && resource.Kind == ResourceKind.Depth)
			throw new WebGpuException($"'{resource.Name}' is a multisampled depth target and a pass samples it; only a multisampled colour target is resolved for sampling.");
		// Multisampled and sampled: drawn into here, resolved out of it into a texture a shader can sample
		var usage = resolves ? WebGpuStateMapping.RenderAttachment : tex.Usage;
		WebGpuInterop.CreateTexture(tex.TextureHandle, isVolume: false, w, h, depthOrLayers: 1, mipCount: 1, formatId, usage, sampleCount: samples, resource.Name);
		tex.ViewHandle = _handles.Allocate(WebGpuHandleAllocator.Views);
		WebGpuInterop.CreateTextureView(tex.ViewHandle, tex.TextureHandle, formatId, WebGpuBindingModel.ViewDimensionFlat, baseMip: 0, mipCount: 1, resource.Name);
		if (!resolves)
			return;
		tex.ResolveTexture = _handles.Allocate(WebGpuHandleAllocator.Textures);
		WebGpuInterop.CreateTexture(tex.ResolveTexture, isVolume: false, w, h, depthOrLayers: 1, mipCount: 1, formatId, WebGpuStateMapping.RenderAttachment | WebGpuStateMapping.TextureBinding,
			sampleCount: 1, resource.Name + ".resolve");
		tex.ResolveView = _handles.Allocate(WebGpuHandleAllocator.Views);
		WebGpuInterop.CreateTextureView(tex.ResolveView, tex.ResolveTexture, formatId, WebGpuBindingModel.ViewDimensionFlat, baseMip: 0, mipCount: 1, resource.Name + ".resolve");
	}

	// A cube target: one six-layer texture, a cube view over all six for sampling (VIEW_DIMENSIONS "cube" in the shim),
	// and a "2d" view of each layer for the pass drawing that face — a render pass attachment must be a single layer.
	private void CreateCubeTexture(ResourceHandle resource, ref ResourceTexture tex)
	{
		var (w, h) = resource.Resolve(_swapWidth, _swapHeight);
		tex.Width = w;
		tex.Height = h;
		tex.TextureHandle = _handles.Allocate(WebGpuHandleAllocator.Textures);
		var formatId = WebGpuFormatMapping.ToWebGpu(resource.Format);
		WebGpuInterop.CreateTexture(tex.TextureHandle, isVolume: false, w, h, resource.Layers, mipCount: 1, formatId, tex.Usage, sampleCount: 1, resource.Name);
		tex.ViewHandle = _handles.Allocate(WebGpuHandleAllocator.Views);
		WebGpuInterop.CreateLayerView(tex.ViewHandle, tex.TextureHandle, formatId, WebGpuBindingModel.ViewDimensionCube, baseLayer: 0, layerCount: resource.Layers, resource.Name);
		tex.FaceViews = new int[resource.Layers];
		for (var face = 0; face < resource.Layers; face++)
		{
			tex.FaceViews[face] = _handles.Allocate(WebGpuHandleAllocator.Views);
			WebGpuInterop.CreateLayerView(tex.FaceViews[face], tex.TextureHandle, formatId, WebGpuBindingModel.ViewDimensionFlat, baseLayer: face, layerCount: 1, $"{resource.Name}[{(CubeFace)face}]");
		}
	}

	private int CreateBuffer(int byteSize, int usage, string label)
	{
		var handle = _handles.Allocate(WebGpuHandleAllocator.Buffers);
		WebGpuInterop.CreateBuffer(handle, Math.Max(byteSize, 4), usage, label);
		return handle;
	}

	/// <summary>The WebGPU view handle for a colour/depth resource (or the backbuffer sentinel).</summary>
	public int ViewHandle(int id) => Texture(id).ViewHandle;

	/// <summary>The view a shader samples: the resolve's, for a multisampled target, else the texture's own.</summary>
	public int SampledViewHandle(int id) => Texture(id) is { Resolves: true } resolved ? resolved.ResolveView : Texture(id).ViewHandle;

	/// <summary>The view a render pass draws into: face <paramref name="layer"/>'s, for a cube target, else <see cref="ViewHandle"/>.</summary>
	public int AttachmentViewHandle(int id, int layer) => Texture(id).FaceViews is { } faces ? faces[layer] : Texture(id).ViewHandle;

	private void ReleaseFaceViews(ref ResourceTexture tex)
	{
		if (tex.FaceViews is not { } faces)
			return;
		foreach (var view in faces)
			_handles.Release(WebGpuHandleAllocator.Views, view);
		tex.FaceViews = null;
	}

	/// <summary>The backing texture handle (or -1 for the backbuffer).</summary>
	public int TextureHandle(int id) => Texture(id).TextureHandle;

	/// <summary>The texture a resource's handle names this frame: for a history's handle, either of its two.</summary>
	public ref ResourceTexture Texture(int id) => ref _textures[_histories.Image(id)];

	/// <summary>The backing GPU buffer handle for a Constants/Storage/Buffer resource (or -1).</summary>
	public int BufferHandle(int id) => _buffers[id];

	/// <summary>Reallocate a growable storage resource's buffer to <paramref name="newByteSize"/> bytes.</summary>
	public void GrowStorage(int id, int newByteSize)
	{
		var resource = _graph.Resources[id];
		_handles.Release(WebGpuHandleAllocator.Buffers, _buffers[id]);
		_buffers[id] = CreateBuffer(newByteSize,
			WebGpuStateMapping.BufferStorage | WebGpuStateMapping.BufferCopyDst, resource.Name);
	}

	/// <summary>Recreate swapchain-sized textures after a canvas resize; fixed-domain resources are untouched.</summary>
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
			if (!tex.SwapchainSized || tex.TextureHandle < 0)
				continue;
			_handles.Release(WebGpuHandleAllocator.Views, tex.ViewHandle);
			_handles.Release(WebGpuHandleAllocator.Textures, tex.TextureHandle);
			ReleaseResolve(ref tex);
			ReleaseFaceViews(ref tex);
			CreateTexture(resource, ref tex);
		}
	}

	private void ReleaseResolve(ref ResourceTexture tex)
	{
		if (!tex.Resolves)
			return;
		_handles.Release(WebGpuHandleAllocator.Views, tex.ResolveView);
		_handles.Release(WebGpuHandleAllocator.Textures, tex.ResolveTexture);
		(tex.ResolveView, tex.ResolveTexture) = (-1, -1);
	}

	public void Dispose()
	{
		foreach (ref var tex in _textures.AsSpan())
		{
			if (tex.ViewHandle >= 0 && !tex.IsBackbuffer)
				_handles.Release(WebGpuHandleAllocator.Views, tex.ViewHandle);
			if (tex.TextureHandle >= 0)
				_handles.Release(WebGpuHandleAllocator.Textures, tex.TextureHandle);
			ReleaseResolve(ref tex);
			ReleaseFaceViews(ref tex);
		}
		foreach (var buffer in _buffers)
			if (buffer >= 0)
				_handles.Release(WebGpuHandleAllocator.Buffers, buffer);
	}
}
