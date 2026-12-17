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
/// The <see cref="IRenderContext"/> the Metal backend hands each pass closure. It encodes the closure's verbs into the
/// pass's render command encoder, with a pipeline baked for the pass's attachment formats (cached per technique and
/// format set) and each resource bound at the index the technique's reflection gives it. Metal binds per draw with no
/// descriptor sets, so nothing is cached between draws but the pipelines, and nothing on this path allocates.
/// <para>
/// A verb the backend does not implement throws, so a graph that needs it fails where it asks rather than drawing
/// without it.
/// </para>
/// </summary>
internal sealed class MetalRenderContext(MetalEngine engine, RecordValidator validation) : IRenderContext, IDisposable
{
	public const int MaxUniformBuffers = GraphLimits.MaxUniformBuffersPerPass;
	public const int MaxStorageBuffers = GraphLimits.MaxStorageBuffersPerPass;
	private const int MaxColorAttachments = 8;

	private readonly Dictionary<PipelineKey, nint> _pipelines = [];

	private MtlRenderEncoder _encoder;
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
	public bool HdrOutput => false;

	/// <summary>Whether a pass's encoder is open, which an abandoned frame must end before it is dropped.</summary>
	public bool Encoding => _encoder.Handle != 0;

	public void BeginFrame(double deltaTime, double time, int slot)
	{
		DeltaTime = deltaTime;
		Time = time;
		_slot = slot;
		Frame++;
	}

	/// <summary>Open a render pass's recording on its encoder, with the formats its pipelines bake against and the
	/// app-written buffers it reads.</summary>
	public void BeginPass(GraphPass pass, MtlRenderEncoder encoder, ReadOnlySpan<Mtl.PixelFormat> colorFormats, Mtl.PixelFormat depthFormat, bool depthReadOnly,
		int samples, ReadOnlySpan<int> constantsIds, ReadOnlySpan<int> storageIds)
	{
		validation.BeginPass(pass);
		if (colorFormats.Length > MaxColorAttachments)
			throw new MetalException($"Pass '{pass.Name}' has {colorFormats.Length} colour attachments; Metal takes {MaxColorAttachments}.");
		_encoder = encoder;
		_colorCount = colorFormats.Length;
		for (var i = 0; i < _colorCount; i++)
			_colorFormats[i] = colorFormats[i];
		_depthFormat = depthFormat;
		_depthReadOnly = depthReadOnly;
		_samples = samples;
		_constantsCount = constantsIds.Length;
		constantsIds.CopyTo(_constantsIds);
		_storageCount = storageIds.Length;
		storageIds.CopyTo(_storageIds);
	}

	/// <summary>Close the pass's encoder.</summary>
	public void EndPass()
	{
		if (_encoder.Handle == 0)
			return;
		_encoder.End();
		_encoder = default;
	}

	public void FullScreen(string technique, params ReadOnlySpan<ResourceHandle> inputs) => FullScreen(technique, default, inputs);

	public void FullScreen(string technique, ReadOnlySpan<float> push, params ReadOnlySpan<ResourceHandle> inputs)
	{
		var template = engine.Template(technique);
		validation.FullScreen(technique, inputs);
		SetPipeline(technique, template);

		var bindings = template.Bindings;
		var transients = engine.Transients;
		var sampler = engine.Samplers.Get(template.Descriptor.LinearFilter, template.Descriptor.Address);
		for (var i = 0; i < inputs.Length && i < bindings.SampledTextures.Length; i++)
		{
			var texture = transients.SampledTexture(inputs[i].Id);
			BindTexture(bindings.SampledTextures[i], texture);
			var slotSampler = bindings.SampledCompared[i] ? engine.Samplers.GetComparison(template.Descriptor.SampleCompare!.Value) : sampler;
			BindSampler(bindings.SampledSamplers[i], slotSampler);
		}
		foreach (var loose in bindings.LooseSamplers)
			BindSampler(loose, sampler);

		BindPassBuffers(template, technique);
		BindPush(bindings, push);
		_encoder.Draw(0, 3, 1); // three fabricated vertices cover the target; no vertex buffer
	}

	// The pipeline for the pass's formats, and the technique's fixed-function state that Metal sets on the encoder.
	private void SetPipeline(string technique, MetalTechniqueTemplate template)
	{
		var key = new PipelineKey(technique, ((ReadOnlySpan<Mtl.PixelFormat>)_colorFormats)[.._colorCount], _depthFormat, _samples);
		if (!_pipelines.TryGetValue(key, out var pipeline))
		{
			pipeline = template.BakeRender(technique, ((ReadOnlySpan<Mtl.PixelFormat>)_colorFormats)[.._colorCount], _depthFormat, _samples);
			_pipelines[key] = pipeline;
		}
		_encoder.SetPipeline(pipeline);
		_encoder.SetCullMode(MetalFormatMapping.ToMetal(template.Descriptor.Cull));
		// Kaldra's front faces wind counter-clockwise in its Y-up clip space, as Metal's default viewport sees them.
		_encoder.SetFrontFacing(Mtl.Winding.CounterClockwise);
		if (_depthFormat != Mtl.PixelFormat.Invalid)
		{
			_encoder.SetDepthStencil(template.DepthState(write: !_depthReadOnly));
			var bias = template.Descriptor.Bias;
			_encoder.SetDepthBias(bias?.Constant ?? 0, bias?.SlopeScale ?? 0f, bias?.Clamp ?? 0f);
		}
	}

	// The pass's .Reads constants fill the technique's uniform slots in order, and its .Reads storage its read-only storage
	// slots, each this frame slot's copy.
	private void BindPassBuffers(MetalTechniqueTemplate template, string technique)
	{
		var bindings = template.Bindings;
		var transients = engine.Transients;
		for (var u = 0; u < bindings.UniformBuffers.Length && u < _constantsCount; u++)
			BindBuffer(bindings.UniformBuffers[u], transients.Buffer(_constantsIds[u], _slot));

		var next = 0;
		for (var s = 0; s < bindings.StorageBuffers.Length; s++)
		{
			if (!bindings.StorageBufferReadOnly[s])
				throw new MetalException($"Technique '{technique}' writes a storage buffer from a draw, which the Metal backend does not bind.");
			if (next >= _storageCount)
				throw new MetalException($"Technique '{technique}' reads {bindings.StorageBuffers.Length} storage buffer(s); its pass reads {_storageCount}.");
			BindBuffer(bindings.StorageBuffers[s], transients.Buffer(_storageIds[next++], _slot));
		}
	}

	// The push floats, padded to the fixed push block, copied into the command stream for both stages.
	private void BindPush(MetalBindingModel bindings, ReadOnlySpan<float> push)
	{
		if (bindings.PushBuffer < 0)
			return;
		Span<byte> block = stackalloc byte[MetalBindingModel.PushBlockSize];
		block.Clear();
		var bytes = MemoryMarshal.AsBytes(push);
		if (bytes.Length > block.Length)
			throw new MetalException($"{push.Length} push floats; the push channel holds {MetalBindingModel.PushBlockSize / sizeof(float)}.");
		bytes.CopyTo(block);
		_encoder.SetVertexBytes(block, bindings.PushBuffer);
		_encoder.SetFragmentBytes(block, bindings.PushBuffer);
	}

	// Slang gives every stage the module's whole parameter list at the same indices, so each resource binds to both.
	private void BindTexture(int index, nint texture)
	{
		if (index < 0)
			return;
		_encoder.SetVertexTexture(texture, index);
		_encoder.SetFragmentTexture(texture, index);
	}

	private void BindSampler(int index, nint sampler)
	{
		if (index < 0)
			return;
		_encoder.SetVertexSampler(sampler, index);
		_encoder.SetFragmentSampler(sampler, index);
	}

	private void BindBuffer(int index, nint buffer)
	{
		if (index < 0 || buffer == 0)
			return;
		_encoder.SetVertexBuffer(buffer, 0, index);
		_encoder.SetFragmentBuffer(buffer, 0, index);
	}

	public void Draw(in DrawCall call) =>
		throw new MetalException($"The Metal backend does not draw meshes (technique '{call.Technique}').");

	public void Dispatch(string technique, (uint X, uint Y, uint Z) groups, ReadOnlySpan<float> push, ReadOnlySpan<ResourceHandle> sampled, ReadOnlySpan<ResourceHandle> storage) =>
		throw new MetalException($"The Metal backend does not dispatch compute (technique '{technique}').");

	public void DispatchSkin(string technique, Mesh skinnedMesh, ReadOnlySpan<Matrix4x4> palette, BufferHandle output, int vertexCount) =>
		throw new MetalException($"The Metal backend does not skin meshes (technique '{technique}').");

	public void DrawList<TVertex>(string technique, DrawListIdentity identity, ReadOnlySpan<TextureRef> textures, ReadOnlySpan<TVertex> vertices,
		ReadOnlySpan<ushort> indices, ReadOnlySpan<DrawCommand> commands, ReadOnlySpan<float> push) where TVertex : unmanaged =>
		throw new MetalException($"The Metal backend does not draw draw lists (technique '{technique}').");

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
