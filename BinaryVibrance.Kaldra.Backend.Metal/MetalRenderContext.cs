using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The <see cref="IRenderContext"/> the Metal backend hands each pass closure. A raster pass's verbs encode into its
/// render command encoder, with a pipeline baked for the pass's attachment formats (cached per technique and format set);
/// a compute pass's into its compute command encoder. Each resource binds at the index the technique's reflection gives
/// it. Metal binds per draw with no descriptor sets, so nothing is cached between draws but the pipelines; small blocks
/// ride the command stream (<c>set*Bytes</c>) and larger per-frame data the engine's upload ring, so nothing on this path
/// allocates.
/// </summary>
internal sealed partial class MetalRenderContext(MetalEngine engine, RecordValidator validation) : IRenderContext, IDisposable
{
	public const int MaxUniformBuffers = GraphLimits.MaxUniformBuffersPerPass;
	public const int MaxStorageBuffers = GraphLimits.MaxStorageBuffersPerPass;
	private const int MaxColorAttachments = MetalPassScope.MaxColors;

	// The most set*Bytes copies into the command stream; a larger block goes through the upload ring.
	private const int MaxInlineBytes = 4096;

	private readonly Dictionary<PipelineKey, nint> _pipelines = [];

	private MtlRenderEncoder _encoder;
	// Whether _encoder draws into a draw list's layer target rather than the pass's own attachments.
	private bool _encoderIsLayer;
	private MtlComputeEncoder _compute;
	private GraphPass? _pass;
	private MetalPassScope _scope;
	private FormatBuffer _colorFormats;
	private int _colorCount;
	private Mtl.PixelFormat _depthFormat;
	private bool _depthReadOnly;
	private int _samples = 1;
	private int _slot;
	private readonly int[] _constantsIds = new int[MaxUniformBuffers];
	private int _constantsCount;
	private readonly int[] _storageIds = new int[MaxStorageBuffers];
	private int _storageCount;

	public double DeltaTime { get; private set; }
	public double Time { get; private set; }
	public long Frame { get; private set; } = -1;
	public bool HdrOutput => engine.HdrOutput;

	/// <summary>Whether a pass's encoder is open, which an abandoned frame must end before it is dropped.</summary>
	public bool Encoding => _encoder.Handle != 0 || _compute.Handle != 0;

	public void BeginFrame(double deltaTime, double time, int slot)
	{
		DeltaTime = deltaTime;
		Time = time;
		_slot = slot;
		Frame++;
	}

	/// <summary>Open a render pass's recording on its encoder, with the attachments it draws into (to close and reopen it
	/// around a draw list's layers), the formats its pipelines bake against and the app-written buffers it reads.</summary>
	public void BeginPass(GraphPass pass, MtlRenderEncoder encoder, in MetalPassScope scope, ReadOnlySpan<Mtl.PixelFormat> colorFormats,
		Mtl.PixelFormat depthFormat, bool depthReadOnly, int samples, ReadOnlySpan<int> constantsIds, ReadOnlySpan<int> storageIds)
	{
		validation.BeginPass(pass);
		if (colorFormats.Length > MaxColorAttachments)
			throw new MetalException($"Pass '{pass.Name}' has {colorFormats.Length} colour attachments; Metal takes {MaxColorAttachments}.");
		_pass = pass;
		_encoder = encoder;
		_encoderIsLayer = false;
		_scope = scope;
		_colorCount = colorFormats.Length;
		for (var i = 0; i < _colorCount; i++)
			_colorFormats[i] = colorFormats[i];
		_depthFormat = depthFormat;
		_depthReadOnly = depthReadOnly;
		_samples = samples;
		SetPassBuffers(constantsIds, storageIds);
	}

	/// <summary>Open a compute pass's recording on its encoder.</summary>
	public void BeginComputePass(GraphPass pass, MtlComputeEncoder encoder, ReadOnlySpan<int> constantsIds, ReadOnlySpan<int> storageIds)
	{
		validation.BeginPass(pass);
		_pass = pass;
		_compute = encoder;
		SetPassBuffers(constantsIds, storageIds);
	}

	private void SetPassBuffers(ReadOnlySpan<int> constantsIds, ReadOnlySpan<int> storageIds)
	{
		_constantsCount = constantsIds.Length;
		constantsIds.CopyTo(_constantsIds);
		_storageCount = storageIds.Length;
		storageIds.CopyTo(_storageIds);
	}

	/// <summary>Close the pass's encoder, storing each attachment as the graph derived.</summary>
	public void EndPass()
	{
		if (_compute.Handle != 0)
		{
			_compute.End();
			_compute = default;
		}
		if (_encoder.Handle == 0)
			return;
		// A draw list's layer encoder (open only when a frame is abandoned part-way through a list) stores its one target
		// as it was opened to, and Metal refuses a store action set on it now; the pass's own attachments were stored when
		// the layer suspended it.
		if (!_encoderIsLayer)
		{
			for (var i = 0; i < _scope.ColorCount; i++)
				_encoder.SetColorStoreAction(_scope.ColorStores[i], i);
			if (_scope.DepthTexture != 0)
				_encoder.SetDepthStoreAction(_scope.DepthStore);
		}
		_encoder.End();
		_encoder = default;
		_encoderIsLayer = false;
	}

	// Close the pass's encoder for a moment, keeping everything it drew: a draw list's layer draws in a render pass of its
	// own, and the pass is opened again after it (ResumePass).
	private void SuspendPass()
	{
		for (var i = 0; i < _scope.ColorCount; i++)
			_encoder.SetColorStoreAction(_scope.ResolveTextures[i] != 0 ? Mtl.StoreAction.StoreAndMultisampleResolve : Mtl.StoreAction.Store, i);
		if (_scope.DepthTexture != 0)
			_encoder.SetDepthStoreAction(Mtl.StoreAction.Store);
		_encoder.End();
		_encoder = default;
	}

	// Open the pass again over what it held, its store actions again left to be decided.
	private void ResumePass()
	{
		var descriptor = MtlRenderPass.Create();
		for (var i = 0; i < _scope.ColorCount; i++)
		{
			var color = descriptor.Color(i);
			color.SetTexture(_scope.ColorTextures[i]);
			color.SetSlice(_scope.ColorSlices[i]);
			color.SetLoadAction(Mtl.LoadAction.Load);
			color.SetStoreAction(Mtl.StoreAction.Unknown);
			if (_scope.ResolveTextures[i] != 0)
				color.SetResolveTexture(_scope.ResolveTextures[i]);
		}
		if (_scope.DepthTexture != 0)
		{
			var depth = descriptor.Depth;
			depth.SetTexture(_scope.DepthTexture);
			depth.SetSlice(_scope.DepthSlice);
			depth.SetLoadAction(Mtl.LoadAction.Load);
			depth.SetStoreAction(Mtl.StoreAction.Unknown);
		}
		_encoder = engine.CommandBuffer.RenderEncoder(descriptor);
		_encoderIsLayer = false;
		SetArea(_scope.Width, _scope.Height);
	}

	// Open a layer's own render pass over its offscreen target, cleared to transparent.
	private void BeginLayerPass(nint target)
	{
		var descriptor = MtlRenderPass.Create();
		var color = descriptor.Color(0);
		color.SetTexture(target);
		color.SetLoadAction(Mtl.LoadAction.Clear);
		color.SetClearColor(new Mtl.ClearColor(0, 0, 0, 0));
		color.SetStoreAction(Mtl.StoreAction.Store);
		_encoder = engine.CommandBuffer.RenderEncoder(descriptor);
		_encoderIsLayer = true;
		SetArea(_scope.Width, _scope.Height);
	}

	private void SetArea(int width, int height)
	{
		_encoder.SetViewport(new Mtl.Viewport(0, 0, width, height, 0, 1));
		_encoder.SetScissor(new Mtl.ScissorRect(0, 0, (nuint)width, (nuint)height));
	}

	// The pipeline for the pass's formats, and the technique's fixed-function state that Metal sets on the encoder.
	private void SetPipeline(string technique, MetalTechniqueTemplate template) =>
		SetPipeline(technique, template, ((ReadOnlySpan<Mtl.PixelFormat>)_colorFormats)[.._colorCount], _depthFormat, _samples);

	// The pipeline for a layer target: the pass's first colour format, no depth, one sample.
	private void SetLayerPipeline(string technique, MetalTechniqueTemplate template) =>
		SetPipeline(technique, template, ((ReadOnlySpan<Mtl.PixelFormat>)_colorFormats)[..1], Mtl.PixelFormat.Invalid, 1);

	private void SetPipeline(string technique, MetalTechniqueTemplate template, ReadOnlySpan<Mtl.PixelFormat> colors, Mtl.PixelFormat depth, int samples)
	{
		if (_encoder.Handle == 0)
			throw new MetalException($"Technique '{technique}' draws outside a raster pass; a compute pass dispatches.");
		var key = new PipelineKey(technique, colors, depth, samples);
		if (!_pipelines.TryGetValue(key, out var pipeline))
		{
			pipeline = template.BakeRender(technique, colors, depth, samples);
			_pipelines[key] = pipeline;
		}
		_encoder.SetPipeline(pipeline);
		_encoder.SetCullMode(MetalFormatMapping.ToMetal(template.Descriptor.Cull));
		// Kaldra's front faces wind counter-clockwise in its Y-up clip space, as Metal's default viewport sees them.
		_encoder.SetFrontFacing(Mtl.Winding.CounterClockwise);
		if (depth != Mtl.PixelFormat.Invalid)
		{
			_encoder.SetDepthStencil(template.DepthState(write: !_depthReadOnly));
			var bias = template.Descriptor.Bias;
			_encoder.SetDepthBias(bias?.Constant ?? 0, bias?.SlopeScale ?? 0f, bias?.Clamp ?? 0f);
		}
	}

	// Each sampled input at its texture index, with the technique's sampler at its sampler index (a comparison sampler
	// for a slot the shader reads by comparison), and the technique's sampler at every loose sampler index.
	private void BindSampled(MetalTechniqueTemplate template, ReadOnlySpan<nint> textures)
	{
		var bindings = template.Bindings;
		var sampler = engine.Samplers.Get(template.Descriptor.LinearFilter, template.Descriptor.Address);
		for (var i = 0; i < textures.Length && i < bindings.SampledTextures.Length; i++)
		{
			BindTexture(bindings.SampledTextures[i], textures[i]);
			var slotSampler = bindings.SampledCompared[i] ? engine.Samplers.GetComparison(template.Descriptor.SampleCompare!.Value) : sampler;
			BindSampler(bindings.SampledSamplers[i], slotSampler);
		}
		foreach (var loose in bindings.LooseSamplers)
			BindSampler(loose, sampler);
	}

	// The uniform slots in the shader's order: the material's parameter block at the slot reflection names for it, the
	// pass's .Reads constants (this frame slot's copies) at the others in order, then the per-draw block, and zeros at any
	// left over, so the shader reads defined memory.
	private void BindUniforms(MetalTechniqueTemplate template, ReadOnlySpan<byte> perDraw, ReadOnlySpan<byte> material)
	{
		var bindings = template.Bindings;
		var reflection = bindings.Reflection;
		var materialSlot = material.Length > 0 ? reflection.MaterialUniformSlot : null;
		var transients = engine.Transients;
		var constant = 0;
		var perDrawPending = perDraw.Length > 0;
		for (var j = 0; j < bindings.UniformBuffers.Length; j++)
		{
			var index = bindings.UniformBuffers[j];
			var declared = reflection.UniformSlotBytes(j);
			if (j == materialSlot)
			{
				BindBlock(index, material, declared);
			}
			else if (constant < _constantsCount)
			{
				BindBuffer(index, transients.Buffer(_constantsIds[constant++], _slot), 0);
			}
			else if (perDrawPending)
			{
				BindBlock(index, perDraw, declared);
				perDrawPending = false;
			}
			else
			{
				BindBlock(index, default, declared);
			}
		}
	}

	// The storage buffers a draw reads: the pass's .Reads storage, in order, this frame slot's copies.
	private void BindReadStorage(MetalTechniqueTemplate template, string technique)
	{
		var bindings = template.Bindings;
		if (bindings.StorageBuffers.Length == 0)
			return;
		if (bindings.StorageBuffers.Length > _storageCount)
			throw new MetalException($"Technique '{technique}' reads {bindings.StorageBuffers.Length} storage buffer(s); its pass reads {_storageCount}. The pass must .Reads each one.");
		template.Reflected.CheckPassStorage(technique, _pass!);
		for (var s = 0; s < bindings.StorageBuffers.Length; s++)
		{
			if (!bindings.StorageBufferReadOnly[s])
				throw new MetalException($"Technique '{technique}' writes a storage buffer from a draw; only a dispatch writes storage.");
			BindBuffer(bindings.StorageBuffers[s], engine.Transients.Buffer(_storageIds[s], _slot), 0);
		}
	}

	// The push floats, padded to the fixed push block.
	private void BindPush(MetalTechniqueTemplate template, string technique, ReadOnlySpan<float> push, uint? tag = null)
	{
		var bindings = template.Bindings;
		if (bindings.PushBuffer < 0)
			return;
		var bytes = MemoryMarshal.AsBytes(push);
		validation.PushFits(technique, bytes.Length + (tag.HasValue ? sizeof(uint) : 0), routesToUniform: false, 0, bindings.PushByteSize);
		Span<byte> block = stackalloc byte[MetalBindingModel.PushBlockSize];
		block.Clear();
		bytes.CopyTo(block);
		if (tag is { } t)
			MemoryMarshal.Write(block[bytes.Length..], in t);
		BindBytes(bindings.PushBuffer, block);
	}

	// A uniform block of at least its declared size, zero-padded: in the command stream when it fits, else in the ring.
	private void BindBlock(int index, ReadOnlySpan<byte> data, int declared)
	{
		var size = Math.Max(16, (Math.Max(data.Length, declared) + 15) & ~15);
		if (size <= MaxInlineBytes)
		{
			Span<byte> block = stackalloc byte[size];
			block.Clear();
			data.CopyTo(block);
			BindBytes(index, block);
			return;
		}
		var (buffer, offset) = engine.Uploads.Reserve(size);
		var target = new MtlBuffer(buffer);
		target.Write(data, offset);
		unsafe
		{
			new Span<byte>(target.Contents + offset + data.Length, size - data.Length).Clear();
		}
		BindBuffer(index, buffer, offset);
	}

	// Slang gives every stage the module's whole parameter list at the same indices, so in a render pass each resource
	// binds to both stages; in a compute pass, to the kernel.
	private void BindTexture(int index, nint texture)
	{
		if (index < 0)
			return;
		if (_compute.Handle != 0)
		{
			_compute.SetTexture(texture, index);
			return;
		}
		_encoder.SetVertexTexture(texture, index);
		_encoder.SetFragmentTexture(texture, index);
	}

	private void BindSampler(int index, nint sampler)
	{
		if (index < 0)
			return;
		if (_compute.Handle != 0)
		{
			_compute.SetSampler(sampler, index);
			return;
		}
		_encoder.SetVertexSampler(sampler, index);
		_encoder.SetFragmentSampler(sampler, index);
	}

	private void BindBuffer(int index, nint buffer, int offset)
	{
		if (index < 0 || buffer == 0)
			return;
		if (_compute.Handle != 0)
		{
			_compute.SetBuffer(buffer, offset, index);
			return;
		}
		_encoder.SetVertexBuffer(buffer, offset, index);
		_encoder.SetFragmentBuffer(buffer, offset, index);
	}

	private void BindBytes(int index, ReadOnlySpan<byte> bytes)
	{
		if (index < 0)
			return;
		if (_compute.Handle != 0)
		{
			_compute.SetBytes(bytes, index);
			return;
		}
		_encoder.SetVertexBytes(bytes, index);
		_encoder.SetFragmentBytes(bytes, index);
	}

	public Texture? ResolveInspectable(int resourceId) => null;

	public (int Width, int Height) SizeOf(ResourceHandle resource)
	{
		ArgumentNullException.ThrowIfNull(resource);
		if (resource.Kind is not (ResourceKind.Color or ResourceKind.Depth or ResourceKind.Persistent or ResourceKind.Backbuffer))
			throw new ArgumentException($"SizeOf: '{resource.Name}' is a {resource.Kind} resource, which has no pixel size; only an image does.", nameof(resource));
		ref var texture = ref engine.Transients.Texture(resource.Id);
		return (texture.Width, texture.Height);
	}

	/// <summary>Release the baked pipelines (a shader reload, or teardown).</summary>
	public void ClearPipelines()
	{
		foreach (var pipeline in _pipelines.Values)
			ObjC.Release(pipeline);
		_pipelines.Clear();
	}

	public void Dispose() => ClearPipelines();

	[InlineArray(MaxColorAttachments)]
	private struct FormatBuffer
	{
		private Mtl.PixelFormat _element0;
	}

	// A pipeline's identity: the technique and the formats and sample count of the pass it draws in. Compared whole, so
	// two format sets never share a pipeline, and a value type, so a lookup allocates nothing.
	private readonly struct PipelineKey : IEquatable<PipelineKey>
	{
		private readonly string _technique;
		private readonly FormatBuffer _colors;
		private readonly int _colorCount;
		private readonly Mtl.PixelFormat _depth;
		private readonly int _samples;

		public PipelineKey(string technique, ReadOnlySpan<Mtl.PixelFormat> colors, Mtl.PixelFormat depth, int samples)
		{
			_technique = technique;
			_colorCount = colors.Length;
			var buffer = default(FormatBuffer);
			for (var i = 0; i < colors.Length; i++)
				buffer[i] = colors[i];
			_colors = buffer;
			_depth = depth;
			_samples = samples;
		}

		public bool Equals(PipelineKey other)
		{
			if (_colorCount != other._colorCount || _depth != other._depth || _samples != other._samples
				|| !string.Equals(_technique, other._technique, StringComparison.Ordinal))
				return false;
			for (var i = 0; i < _colorCount; i++)
				if (_colors[i] != other._colors[i])
					return false;
			return true;
		}

		public override bool Equals(object? obj) => obj is PipelineKey other && Equals(other);

		public override int GetHashCode()
		{
			var hash = new HashCode();
			hash.Add(_technique, StringComparer.Ordinal);
			for (var i = 0; i < _colorCount; i++)
				hash.Add(_colors[i]);
			hash.Add(_depth);
			hash.Add(_samples);
			return hash.ToHashCode();
		}
	}
}
