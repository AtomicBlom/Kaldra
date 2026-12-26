using System.Numerics;

using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

internal sealed partial class MetalEngine
{
	protected override void RenderFrame(FrameInputs inputs)
	{
		DrainShaderReloads();
		ServicePendingUploads();
		if (Graph is null || _transients is null)
			throw new InvalidOperationException("No active graph; call SetGraph before Render.");

		_slot = (int)(_frame % FrameSlots);
		WaitForSlot(_slot);
		_uploads.Begin(_slot);
		_layerTargets.BeginFrame();

		// What Metal hands back autoreleased this frame (the command buffer, its encoders, the drawable, the pass
		// descriptors) is freed when this pool drains, rather than whenever the host's run loop next drains its own.
		var pool = ObjC.PushPool();
		try
		{
			var capturePath = TakeCapturePath(CaptureLayout, BackbufferFormat);
			if (!_presentTarget.Acquire(_slot, capturePath is not null || _readsBackbuffer, out var image))
			{
				KaldraLog.Warning("[metal] The layer had no drawable free; the frame is skipped.");
				return;
			}
			_drawable = image.Drawable;
			_backbuffer = image.Texture;
			// A backbuffer a blit can't read leaves the request in CapturePath, for the next frame's.
			_capturePath = image.Readable ? capturePath : null;
			_transients.SetBackbuffer(image.Texture);
			_commandBuffer = MtlCommandBuffer.From(_queue);
			FlushTexelWrites();
			_context.BeginFrame(inputs.DeltaSeconds, inputs.Time, _slot);
			RecordAndSubmitFrame();
			// A frame abandoned part-way commits nothing, so its texture updates stay for the next one.
			ForgetTexelWrites();
			_frame++;
			// After the frame is submitted, so a capture that fails to write fails the call without unwinding a frame the
			// GPU already has.
			if (_capturePath is not null)
				WriteCapture(_capturePath);
		}
		finally
		{
			_commandBuffer = default;
			_drawable = 0;
			ObjC.PopPool(pool);
		}
	}

	protected override void SubmitFrame()
	{
		if (_drawable != 0)
			_commandBuffer.Present(_drawable);
		_inFlight[_slot] = new MtlCommandBuffer(ObjC.Retain(_commandBuffer.Handle));
		_textures.FrameSubmitted();
		_commandBuffer.Commit();
		_timestamps?.Submitted();
	}

	// Nothing was committed, so nothing reached the GPU. The CPU-written buffers hold what was written into them, which
	// stands; an encoder a pass left open is closed, as Metal requires of every encoder before its command buffer goes.
	protected override void AbandonFrame()
	{
		try
		{
			_context.EndPass();
		}
		catch (Exception e)
		{
			KaldraLog.Error($"[metal] Closing an abandoned frame's encoder failed: {e.Message}");
		}

		// CapturePath still holds the request, so the next frame takes the capture.
		ReleaseCaptureBuffer();
		_capturePath = null;
		_timestamps?.Abandoned();
	}

	protected override int ShadowSlot => _slot;

	protected override int ShadowSlotCount => FrameSlots;

	protected override void WriteConstantsShadow(int id, ReadOnlySpan<byte> bytes) => _transients!.Write(id, _slot, bytes);

	protected override void WriteStorageShadow(int id, ReadOnlySpan<byte> bytes) => _transients!.Write(id, _slot, bytes);

	// Metal tracks hazards between encoders itself, and a multisampled target is resolved by its own pass's store
	// action, so no transition needs a command of its own.
	protected override void EmitTransitions(ReadOnlySpan<ResourceTransition> transitions) { }

	protected override void RecordComputePass(PassBarriers pass)
	{
		Span<int> constantsIds = stackalloc int[MetalRenderContext.MaxUniformBuffers];
		var constantsCount = pass.Pass.ResourceIdsWith(AccessKind.ReadUniform, constantsIds);
		Span<int> storageIds = stackalloc int[MetalRenderContext.MaxStorageBuffers];
		var storageCount = pass.Pass.ResourceIdsWith(AccessKind.ReadStorage, storageIds);

		_context.BeginComputePass(pass.Pass, OpenComputeEncoder(), constantsIds[..constantsCount], storageIds[..storageCount]);
		pass.Pass.Record?.Invoke(_context);
		_context.EndPass();
	}

	// Each attachment opens with its derived load action and leaves its store action to be decided (Unknown): the context
	// applies the derived one when the pass ends, or stores everything when a draw list's layer closes the pass part-way.
	protected override void RecordRasterPass(PassBarriers pass)
	{
		Span<int> constantsIds = stackalloc int[MetalRenderContext.MaxUniformBuffers];
		var constantsCount = pass.Pass.ResourceIdsWith(AccessKind.ReadUniform, constantsIds);
		Span<int> storageIds = stackalloc int[MetalRenderContext.MaxStorageBuffers];
		var storageCount = pass.Pass.ResourceIdsWith(AccessKind.ReadStorage, storageIds);

		var transients = _transients!;
		var descriptor = MtlRenderPass.Create();
		var scope = default(MetalPassScope);
		Span<Mtl.PixelFormat> colorFormats = stackalloc Mtl.PixelFormat[pass.Attachments.Length];
		var depthFormat = Mtl.PixelFormat.Invalid;
		var depthReadOnly = false;
		var samples = 1;
		foreach (var a in pass.Attachments)
		{
			ref var tex = ref transients.Texture(a.Resource.Id);
			samples = tex.Samples;
			if (scope.Width == 0)
				(scope.Width, scope.Height) = (tex.Width, tex.Height);
			var slice = tex.IsCube ? a.Layer : 0;
			if (a.State == ResourceState.ColorAttachment)
			{
				var i = scope.ColorCount++;
				if (i >= MetalPassScope.MaxColors)
					throw new MetalException($"Pass '{pass.Pass.Name}' has more than {MetalPassScope.MaxColors} colour attachments.");
				var color = descriptor.Color(i);
				color.SetTexture(tex.Texture.Handle);
				color.SetSlice(slice);
				color.SetLoadAction(ToLoad(a.Load));
				var clear = a.ClearValue ?? Vector4.Zero;
				color.SetClearColor(new Mtl.ClearColor(clear.X, clear.Y, clear.Z, clear.W));
				color.SetStoreAction(Mtl.StoreAction.Unknown);
				scope.ColorTextures[i] = tex.Texture.Handle;
				scope.ColorSlices[i] = slice;
				if (tex.Resolves)
				{
					color.SetResolveTexture(tex.ResolveTexture.Handle);
					scope.ResolveTextures[i] = tex.ResolveTexture.Handle;
					scope.ColorStores[i] = a.Store == StoreAction.Store ? Mtl.StoreAction.StoreAndMultisampleResolve : Mtl.StoreAction.MultisampleResolve;
				}
				else
				{
					scope.ColorStores[i] = ToStore(a.Store);
				}
				colorFormats[i] = tex.Format;
			}
			else
			{
				var depth = descriptor.Depth;
				depth.SetTexture(tex.Texture.Handle);
				depth.SetSlice(slice);
				depth.SetLoadAction(ToLoad(a.Load));
				depth.SetStoreAction(Mtl.StoreAction.Unknown);
				// The derived clear: 1 for a conventional depth target, 0 for a reversed-Z one.
				depth.SetClearDepth(a.DepthClear ?? 1f);
				scope.DepthTexture = tex.Texture.Handle;
				scope.DepthSlice = slice;
				scope.DepthStore = ToStore(a.Store);
				depthFormat = tex.Format;
				depthReadOnly = a.State == ResourceState.DepthReadOnly;
			}
		}

		var encoder = OpenRenderEncoder(descriptor);
		encoder.SetViewport(new Mtl.Viewport(0, 0, scope.Width, scope.Height, 0, 1));
		encoder.SetScissor(new Mtl.ScissorRect(0, 0, (nuint)scope.Width, (nuint)scope.Height));
		_context.BeginPass(pass.Pass, encoder, in scope, colorFormats[..scope.ColorCount], depthFormat, depthReadOnly, samples,
			constantsIds[..constantsCount], storageIds[..storageCount]);
		pass.Pass.Record?.Invoke(_context);
		_context.EndPass();
	}

	// The frame's tail: a requested capture's copy. Metal tracks hazards itself, so the backbuffer needs no final
	// transition to be presented.
	protected override void FinishFrame() => RecordCapture();

	protected override void BeginLabel(string name)
	{
		if (!_labels.TryGetValue(name, out var label))
			_labels[name] = label = ObjC.NewString(name);
		_commandBuffer.PushDebugGroup(label);
	}

	protected override void EndLabel() => _commandBuffer.PopDebugGroup();

	private static Mtl.LoadAction ToLoad(LoadAction load) => load switch
	{
		LoadAction.Clear => Mtl.LoadAction.Clear,
		LoadAction.Load => Mtl.LoadAction.Load,
		_ => Mtl.LoadAction.DontCare,
	};

	private static Mtl.StoreAction ToStore(StoreAction store) =>
		store == StoreAction.Store ? Mtl.StoreAction.Store : Mtl.StoreAction.DontCare;
}
