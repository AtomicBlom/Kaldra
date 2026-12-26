using BinaryVibrance.Kaldra.Assets;
using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Animation;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The Metal engine: the <see cref="EngineBase"/> that records the backend-neutral graph plan into Metal command
/// buffers and presents into the host's <c>CAMetalLayer</c>, or, offscreen, into textures of its own
/// (<see cref="IMetalPresentTarget"/>). Metal tracks hazards between a queue's encoders itself, so, as on WebGPU, the
/// plan's barriers are not emitted; only each attachment's load and store actions reach the render pass descriptors. Two
/// frames are in flight: a frame slot's CPU-written buffers are rewritten only once the command buffer that last read
/// them has completed.
/// </summary>
internal sealed partial class MetalEngine : EngineBase
{
	/// <summary>Frames the CPU may record ahead of the GPU.</summary>
	private const int FrameSlots = 2;

	// What the frame draws into and a capture copies out of: linear half floats for HDR output, sRGB bytes otherwise.
	private Mtl.PixelFormat BackbufferFormat => _presentTarget.Format;

	/// <summary>
	/// Whether the frame is HDR: <see cref="EngineSettings.HdrOutput"/> asked for, and granted by the present target, which
	/// is always so offscreen and, on a layer, where the system can show extended dynamic range.
	/// </summary>
	internal bool HdrOutput => _presentTarget.HdrActive;

	private CaptureLayout CaptureLayout => MetalFormatMapping.CaptureLayoutOf(BackbufferFormat);

	private readonly MetalEngineSettings _settings;
	private readonly MtlDevice _device;
	private readonly nint _queue;
	private readonly IMetalPresentTarget _presentTarget;
	private readonly MetalSamplerCache _samplers;
	private readonly MetalMeshStore _meshes;
	private readonly MetalTextureStore _textures;
	private readonly MetalUploadRing _uploads;
	private readonly MetalLayerTargets _layerTargets;
	private readonly MetalRenderContext _context;
	private readonly bool _mirrorClampToEdge;
	private readonly Dictionary<string, MetalTechniqueTemplate> _templates = [];
	private readonly MtlCommandBuffer[] _inFlight = new MtlCommandBuffer[FrameSlots];
	// Debug-group names as NSStrings, made once each, so a labelled frame allocates nothing.
	private readonly Dictionary<string, nint> _labels = [];
	private readonly AssetWatcher? _shaderWatcher;

	private MetalTransientResources? _transients;
	private MtlCommandBuffer _commandBuffer;
	private nint _drawable;
	// This frame's backbuffer, and the capture it is copied out for: the path, and the shared buffer the copy lands in.
	private nint _backbuffer;
	private string? _capturePath;
	private MtlBuffer _captureBuffer;
	private long _frame;
	private int _slot;
	private int _width;
	private int _height;
	// Whether the graph reads the backbuffer back, which a blit can do only from a drawable that isn't framebuffer-only.
	private bool _readsBackbuffer;

	// Texture updates made between frames: the texels, back to back, and where each update's lie. They are copied into the
	// next frame's uploads and blitted at the start of its command buffer, so an update waits for no frame in flight.
	private readonly List<PendingTexelWrite> _texelWrites = [];
	private byte[] _texelBytes = [];
	private int _texelBytesUsed;

	public MetalEngine(object surface, int width, int height, MetalEngineSettings settings)
		: base(settings)
	{
		_settings = settings;
		_device = MtlDevice.CreateSystemDefault();
		if (_device.Handle == 0)
			throw new MetalException("This system has no Metal device.");
		_queue = _device.NewCommandQueue();
		ObjC.SetLabel(_queue, "Kaldra");
		_width = Math.Max(1, width);
		_height = Math.Max(1, height);

		// The present target settles the backbuffer's format, and whether HDR output was granted.
		_presentTarget = surface switch
		{
			MetalSurface layer => new MetalLayerPresentTarget(layer, _device, settings.HdrOutput, _width, _height),
			OffscreenSurface => new MetalOffscreenTarget(_device, settings.HdrOutput, FrameSlots, _width, _height),
			_ => throw new ArgumentException($"The Metal backend draws into a {nameof(MetalSurface)} or offscreen; got {surface.GetType().Name}.", nameof(surface)),
		};

		KaldraLog.Info($"[metal] backbuffer format={BackbufferFormat}, hdr={HdrOutput}");

		_samplers = new MetalSamplerCache(_device);
		_meshes = new MetalMeshStore(_device);
		_textures = new MetalTextureStore(_device);
		_uploads = new MetalUploadRing(_device, FrameSlots, 1 << 20, "per-frame uploads");
		_layerTargets = new MetalLayerTargets(_device);
		_context = new MetalRenderContext(this, Validation);
		_mirrorClampToEdge = _device.SupportsMirrorClampToEdge;
		DeviceName = _device.Name;
		SetUpTiming();
		Capabilities = new EngineCapabilities
		{
			GpuTiming = _timestamps is not null,
			AsyncCompute = false,
			SampleCounts = SampleCounts.X1 | (_device.SupportsTextureSampleCount(4) ? SampleCounts.X4 : 0),
			MaxColorAttachments = 8,
			// A constant buffer's offset must be a multiple of 256 on some Mac GPUs; Apple's own take less, and 256 suits both.
			MinUniformBufferOffsetAlignment = 256,
			// Filtering a 32-bit float texture is an Apple7 feature; not every device the backend runs on has it.
			Float32Filterable = false,
			// Only the oldest Apple GPUs have less than 16384 (the A8, 8192); a Mac's never do
			MaxTextureSize = OperatingSystem.IsMacOS() || _device.SupportsFamily(Mtl.GpuFamily.Apple3) ? 16384 : 8192,
			MaxTextureLayers = 2048,
			MaxVolumeSize = 2048,
		};

		// Shader hot-reload, opt-in: an external process rewrites an app's loose .metal source or its .metal.json sidecar
		// under ShaderDirectory, and the techniques that use it are rebuilt before the next frame records. Off by default.
		if (settings.WatchShaderDirectory)
		{
			var source = new LayeredAssetSource(settings.ShaderDirectory);
			_shaderWatcher = new AssetWatcher(source, [".metal", ".json"], debounceMs: 150);
			_shaderWatcher.Changed += OnShaderArtifactChanged;
			KaldraLog.Info($"watching shaders for hot-reload: {settings.ShaderDirectory}");
		}
	}

	// Background-thread watcher callback: map the changed artifact back to its shader name and, if a technique uses it,
	// queue it for the render thread to reload. No GPU work here.
	private void OnShaderArtifactChanged(string leaf)
	{
		var shader = Path.GetFileNameWithoutExtension(leaf); // "gbuffer.metal" → "gbuffer"; "gbuffer.metal.json" → "gbuffer.metal"
		if (shader.EndsWith(".metal", StringComparison.OrdinalIgnoreCase))
			shader = shader[..^".metal".Length];
		QueueShaderReload(shader);
	}

	public override string BackendName => "Metal";

	public override string DeviceName { get; }

	public override EngineCapabilities Capabilities { get; }

	internal MetalSamplerCache Samplers => _samplers;

	internal MetalMeshStore Meshes => _meshes;

	/// <summary>This frame slot's per-frame uploads: CPU instance streams, draw-list geometry, bone palettes, large blocks.</summary>
	internal MetalUploadRing Uploads => _uploads;

	internal MetalLayerTargets LayerTargets => _layerTargets;

	internal ReadOnlySpan<int> MaterialTextures(int materialId) => Materials.TexturesOf(materialId);

	internal void ValidateMaterial(Material material, string technique) => Materials.ValidateAgainst(material, technique);

	internal ReadOnlySpan<byte> MaterialParameters(int materialId) => Materials.ParametersOf(materialId);

	internal MetalTransientResources Transients => _transients ?? throw new MetalException("No active graph: SetGraph must run before a pass records.");

	internal MetalTechniqueTemplate Template(string name) =>
		_templates.TryGetValue(name, out var template) ? template : throw new TechniqueNotDefinedException(name);

	// The engine's own shaders are embedded under "<assembly>.Shaders." (the build's KaldraEmbedManifestPrefix).
	private static readonly string EmbeddedShaderPrefix = typeof(MetalEngine).Assembly.GetName().Name + ".Shaders.";

	protected override TechniqueShape BakeTechnique(string name, TechniqueDescriptor descriptor)
	{
		// The other backends require mirror-clamp of every device; here an older Apple GPU lacks it, and a technique that
		// asks for it is refused rather than given another mode.
		if (descriptor.Address == SamplerAddress.MirrorClampToEdge && !_mirrorClampToEdge)
			throw new MetalException($"Technique '{name}' samples with SamplerAddress.MirrorClampToEdge, which this GPU ({DeviceName}) has no mode for; it takes it from the Apple7 family (A14, M1) on.");
		var source = System.Text.Encoding.UTF8.GetString(ResolveShaderAsset(descriptor.Shader, ".metal")!);
		var reflection = ResolveShaderAsset(descriptor.Shader, ".metal.json");
		var template = MetalTechniqueTemplate.Create(_device, source, reflection, descriptor);
		if (_templates.Remove(name, out var previous))
			previous.Dispose();
		_templates[name] = template;

		var shape = template.Bindings.Reflection;
		return new TechniqueShape(
			new MaterialLayout(template.SampleCount, shape.MaterialParameterBytes, template.Bindings.ComparedCount),
			[.. shape.UniformBufferBytes],
			template.Bindings.PushByteSize,
			descriptor.HasListPush ? template.Bindings.PushByteSize : 0,
			ShaderBindingMap.From(shape).SampledTextures);
	}

	// A logical shader's Metal source (required) or reflection sidecar (absent for a shader that binds nothing): the
	// engine's own are embedded here, an app's are under the settings' ShaderDirectory or come through its ShaderResolver.
	private byte[]? ResolveShaderAsset(string name, string extension)
	{
		using var embedded = typeof(MetalEngine).Assembly.GetManifestResourceStream(EmbeddedShaderPrefix + name + extension);
		if (embedded is not null)
		{
			var bytes = new byte[embedded.Length];
			embedded.ReadExactly(bytes);
			return bytes;
		}
		var path = Path.Combine(_settings.ShaderDirectory, name + extension);
		if (File.Exists(path))
			return File.ReadAllBytes(path);
		var resolved = _settings.ShaderResolver?.Invoke(name + extension);
		if (resolved is not null || extension != ".metal")
			return resolved;
		throw new ShaderAssetMissingException(name,
			$"Shader '{name}{extension}' not found: neither embedded ('{EmbeddedShaderPrefix}{name}{extension}'), on disk ('{path}'), " +
			$"nor by the settings' ShaderResolver ({(_settings.ShaderResolver is null ? "none set" : "it returned null")}). Is the app built with KaldraEmitMetal?");
	}

	protected override void ResetPipelineCaches()
	{
		_context.ClearPipelines();
		foreach (var template in _templates.Values)
			template.Dispose();
		_templates.Clear();
	}

	protected override void ReleaseGraphResources()
	{
		ReleaseReadbacks();
		_transients?.Dispose();
		_transients = null;
	}

	protected override void RebuildGraphResources(RenderGraph authored, RenderGraph executed)
	{
		_transients = new MetalTransientResources(_device, executed, Barriers, Histories, BackbufferFormat, _width, _height, FrameSlots);
		RebuildReadbacks();
		RebuildTiming();
	}

	protected override void GrowStorage(int id, int newByteSize)
	{
		_transients!.GrowStorage(id, newByteSize);
		ForgetUploadedShadows();
	}

	public override void Resize(int width, int height)
	{
		_width = Math.Max(1, width);
		_height = Math.Max(1, height);
		WaitIdle();
		_presentTarget.Resize(_width, _height);
		_transients?.Resize(_width, _height);
		RebuildReadbacks();
	}

	public override void WaitIdle()
	{
		for (var slot = 0; slot < FrameSlots; slot++)
			WaitForSlot(slot);
	}

	// Wait for the command buffer a frame slot last submitted, and report it if the GPU failed it; then hand on what it
	// read back and the pass timings it sampled.
	private void WaitForSlot(int slot)
	{
		var commandBuffer = _inFlight[slot];
		if (commandBuffer.Handle == 0)
			return;
		commandBuffer.WaitUntilCompleted();
		var failed = commandBuffer.Status == Mtl.CommandBufferStatus.Error;
		if (failed)
			KaldraLog.Error($"[metal] A frame failed on the GPU: {commandBuffer.ErrorDescription}");
		else
			DeliverReadbacks(slot);
		DownloadTimings(slot, failed);
		ObjC.Release(commandBuffer.Handle);
		_inFlight[slot] = default;
	}

	protected override Mesh UploadMesh(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices) => _meshes.Create(vertices, indices);

	protected override Mesh UploadMesh<T>(ReadOnlySpan<T> vertices, VertexLayout layout, ReadOnlySpan<uint> indices)
	{
		var stride = System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
		if (stride != layout.Stride)
			throw new MetalException($"Vertex element size ({stride} bytes) does not match the layout stride ({layout.Stride} bytes).");
		return _meshes.Create(System.Runtime.InteropServices.MemoryMarshal.AsBytes(vertices), stride, indices);
	}

	protected override Mesh UploadSkinnedMesh(ReadOnlySpan<SkinnedVertex> vertices, ReadOnlySpan<uint> indices) => _meshes.CreateSkinned(vertices, indices);

	protected override void RetireMesh(Mesh mesh) => _meshes.Release(mesh.Id);

	protected override Texture UploadTexture(TextureData data) => _textures.Create(data);

	protected override Texture MakeBlankTexture(in TextureDescriptor descriptor) => _textures.CreateBlank(descriptor);

	protected override TextureDescriptor DescriptorOf(Texture texture) => _textures.DescriptorOf(texture.Id);

	protected override void RetireTexture(Texture texture) => _textures.Release(texture.Id);

	// Into a texture no frame could be sampling, at once. Otherwise kept until the next frame, which blits it into the texture
	// ahead of its passes (FlushTexelWrites). The scratch grows geometrically and stays, so steady updates allocate nothing.
	protected override void WriteTexels(Texture texture, int level, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		if (_textures.TryWriteNow(texture.Id, level, region, texels))
			return;
		var needed = _texelBytesUsed + texels.Length;
		if (needed > _texelBytes.Length)
			Array.Resize(ref _texelBytes, Math.Max(needed, _texelBytes.Length * 2));
		texels.CopyTo(_texelBytes.AsSpan(_texelBytesUsed));
		_texelWrites.Add(new PendingTexelWrite(texture.Id, level, region, _texelBytesUsed, texels.Length));
		_texelBytesUsed = needed;
	}

	// Blit the updates made since the last frame into their textures, first in this frame's command buffer. Metal orders
	// the blit after the submitted frames that sample a texture and before this frame's passes. A texture released since
	// its update is skipped.
	private void FlushTexelWrites()
	{
		if (_texelWrites.Count == 0)
			return;
		var blit = _commandBuffer.BlitEncoder();
		foreach (var write in _texelWrites)
		{
			if (!_textures.IsLive(write.TextureId))
				continue;
			var (buffer, offset) = _uploads.Write(_texelBytes.AsSpan(write.Offset, write.Length));
			_textures.EncodeWrite(blit, write.TextureId, write.Level, write.Region, buffer, offset);
		}
		blit.End();
	}

	// The updates reached a committed command buffer.
	private void ForgetTexelWrites()
	{
		_texelWrites.Clear();
		_texelBytesUsed = 0;
	}

	private readonly record struct PendingTexelWrite(int TextureId, int Level, TextureRegion Region, int Offset, int Length);

	internal nint TextureHandle(int textureId) => _textures.Handle(textureId);

	public override void Dispose()
	{
		_shaderWatcher?.Dispose(); // stop the hot-reload watcher before tearing the device down
		WaitIdle();
		ReleaseReadbacks();
		ReleaseTiming();
		_transients?.Dispose();
		_uploads.Dispose();
		_layerTargets.Dispose();
		_presentTarget.Dispose();
		_transients = null;
		_context.Dispose();
		foreach (var template in _templates.Values)
			template.Dispose();
		_templates.Clear();
		_samplers.Dispose();
		_meshes.Dispose();
		_textures.Dispose();
		foreach (var label in _labels.Values)
			ObjC.Release(label);
		_labels.Clear();
		ObjC.Release(_queue);
		ObjC.Release(_device.Handle);
	}
}
