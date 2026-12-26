using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Core.Primitives;

namespace BinaryVibrance.Kaldra.Backend.Metal;

internal sealed partial class MetalRenderContext
{
	// Set once a list has nested layers past the cap, so the diagnostic is one line per context rather than per frame.
	private bool _warnedLayerNesting;

	/// <summary>
	/// Draw a list's commands, each its own indexed draw over the list's geometry with its texture, scissor and tag. A
	/// group-opacity layer closes the pass, draws its subtree at full alpha into an offscreen target in a render pass of
	/// its own, then opens the pass again over what it held and composites the target once, faded. The geometry goes into
	/// this frame's uploads every frame; <paramref name="identity"/> is not needed to keep it.
	/// </summary>
	public void DrawList<TVertex>(string technique, DrawListIdentity identity, ReadOnlySpan<TextureRef> textures, ReadOnlySpan<TVertex> vertices,
		ReadOnlySpan<ushort> indices, ReadOnlySpan<DrawCommand> commands, ReadOnlySpan<float> push) where TVertex : unmanaged
	{
		validation.DrawList(technique, identity, textures);
		CheckStreamRevision(identity);

		if (commands.IsEmpty || vertices.IsEmpty || indices.IsEmpty || textures.IsEmpty)
			return;

		var template = engine.Template(technique);
		if (template.VertexBufferIndex < 0 || template.SampleCount == 0)
			throw new MetalException($"Draw-list technique '{technique}' must read a vertex stream and sample a texture.");
		var (vertexBuffer, vertexOffset) = engine.Uploads.Write(MemoryMarshal.AsBytes(vertices));
		var (indexBuffer, indexOffset) = engine.Uploads.Write(MemoryMarshal.AsBytes(indices));
		var sampler = engine.Samplers.Get(template.Descriptor.LinearFilter, template.Descriptor.Address);

		// Layers need an overlay-vertex list (the only one with the markers), a colour target, and the push that maps the
		// list's pixels to clip space, to size the composite. Without them the markers draw nothing, as on the other backends.
		var width = _scope.Width;
		var height = _scope.Height;
		var layersSupported = Unsafe.SizeOf<TVertex>() == Unsafe.SizeOf<OverlayVertex>()
			&& _colorCount > 0 && width > 0 && height > 0 && push.Length >= 2 && push[0] != 0 && push[1] != 0;
		var overlay = layersSupported ? MemoryMarshal.Cast<TVertex, OverlayVertex>(vertices) : default;
		if (layersSupported)
			engine.LayerTargets.Configure(width, height, _colorFormats[0]);
		var surfaceWidth = layersSupported ? 2f / push[0] : width;
		var surfaceHeight = layersSupported ? 2f / push[1] : height;

		SetPipeline(technique, template);
		_encoder.SetVertexBuffer(vertexBuffer, vertexOffset, template.VertexBufferIndex);

		var walker = new DrawListWalker(commands, textures, overlay, layersSupported, width, height, surfaceWidth, surfaceHeight);
		while (walker.MoveNext())
		{
			if (walker.Step == DrawListStep.BeginLayer)
			{
				if (walker.Depth == 0)
					SuspendPass();
				else
					_encoder.End();
				BeginLayerPass(engine.LayerTargets.Acquire(walker.Depth));
				SetLayerPipeline(technique, template);
				_encoder.SetVertexBuffer(vertexBuffer, vertexOffset, template.VertexBufferIndex);
				continue;
			}

			if (walker.Step == DrawListStep.EndLayer)
			{
				var closed = engine.LayerTargets.Acquire(walker.Depth);
				_encoder.End();
				ReopenParent(technique, template, walker.Depth - 1);
				CompositeLayer(template, technique, sampler, closed, walker.Tint, push, walker.Bounds, surfaceWidth, surfaceHeight);
				_encoder.SetVertexBuffer(vertexBuffer, vertexOffset, template.VertexBufferIndex);
				continue;
			}

			var (clipX, clipY, clipW, clipH) = walker.Scissor;
			if (clipW <= 0 || clipH <= 0)
				continue;
			BindTexture(template.Bindings.SampledTextures[0], SampledTexture(walker.TextureId));
			BindSampler(template.Bindings.SampledSamplers[0], sampler);
			BindPush(template, technique, push[..Math.Min(push.Length, DrawListGeometry.MaxListPushFloats)], walker.Tag);
			_encoder.SetScissor(new Mtl.ScissorRect((nuint)clipX, (nuint)clipY, (nuint)clipW, (nuint)clipH));
			_encoder.DrawIndexed(walker.IndexCount, Mtl.IndexType.UInt16, indexBuffer, indexOffset + walker.IndexOffset * sizeof(ushort), 1, walker.VertexOffset, 0);
		}

		if (walker.NestingExceeded)
			DrawListGeometry.WarnLayerNestingExceeded(ref _warnedLayerNesting, walker.DeepestNesting);

		// A well-formed list balances its markers, but a layer is never left open: the engine ends the pass's own scope.
		while (walker.TryUnwind(out var abandoned))
		{
			_encoder.End();
			ReopenParent(technique, template, abandoned - 1);
		}
		_encoder.SetScissor(new Mtl.ScissorRect(0, 0, (nuint)width, (nuint)height));
	}

	// Each stable stream's last frame and revision. This backend uploads a list's geometry every frame, so two revisions in
	// one frame would draw correctly here; they are refused anyway, as on the backends that keep a stream's buffers, so an
	// app that breaks the rule finds out on every backend rather than on some.
	private readonly Dictionary<int, (long Frame, uint Revision)> _streamRevisions = [];

	private void CheckStreamRevision(in DrawListIdentity identity)
	{
		if (!identity.IsStable)
			return;
		if (_streamRevisions.TryGetValue(identity.Stream, out var last) && last.Frame == Frame && last.Revision != identity.Revision)
			throw new MetalException(
				$"Draw-list stream {identity.Stream} was submitted twice in one frame, at revisions {last.Revision} and {identity.Revision}. A " +
				"stable stream holds one kept buffer per frame slot on the other backends, so the second submission would overwrite the " +
				"first before it draws. Give the submissions distinct stream ids, or pass DrawListIdentity.Transient.");
		_streamRevisions[identity.Stream] = (Frame, identity.Revision);
	}

	// Open whatever the just-closed layer drew over: the layer at parentDepth when it was nested, else the pass itself.
	private void ReopenParent(string technique, MetalTechniqueTemplate template, int parentDepth)
	{
		if (parentDepth >= 0)
		{
			var descriptor = MtlRenderPass.Create();
			var color = descriptor.Color(0);
			color.SetTexture(engine.LayerTargets.Acquire(parentDepth));
			color.SetLoadAction(Mtl.LoadAction.Load);
			color.SetStoreAction(Mtl.StoreAction.Store);
			_encoder = engine.OpenRenderEncoder(descriptor);
			_encoderIsLayer = true;
			SetArea(_scope.Width, _scope.Height);
			SetLayerPipeline(technique, template);
			return;
		}
		ResumePass();
		SetPipeline(technique, template);
	}

	// The texture a TextureRef.BindingId names: an app texture, or, offset by DebugTextureBase, a graph resource the pass samples.
	private nint SampledTexture(int textureId) => textureId >= InspectableResource.DebugTextureBase
		? engine.Transients.SampledTexture(textureId - InspectableResource.DebugTextureBase)
		: engine.TextureHandle(textureId);

	// Composite a finished layer into its parent: one image quad over the group that samples the layer, multiplied by the
	// group's premultiplied tint, so the whole subtree fades once. Its push is the list's with HDR off and the image tag.
	private void CompositeLayer(MetalTechniqueTemplate template, string technique, nint sampler, nint layer, Half4 tint, ReadOnlySpan<float> push,
		(float X0, float Y0, float X1, float Y1) bounds, float surfaceWidth, float surfaceHeight)
	{
		Span<OverlayVertex> quad = stackalloc OverlayVertex[DrawListGeometry.CompositeQuadVertexCount];
		DrawListGeometry.WriteCompositeQuad(bounds, surfaceWidth, surfaceHeight, tint, quad);
		var (buffer, offset) = engine.Uploads.Write(MemoryMarshal.AsBytes(quad));
		_encoder.SetVertexBuffer(buffer, offset, template.VertexBufferIndex);

		Span<float> compositePush = stackalloc float[DrawListGeometry.MaxListPushFloats];
		compositePush.Clear();
		var count = Math.Min(push.Length, DrawListGeometry.MaxListPushFloats);
		push[..count].CopyTo(compositePush);
		if (count > DrawListGeometry.HdrPushSlot)
			compositePush[DrawListGeometry.HdrPushSlot] = 0f;
		BindTexture(template.Bindings.SampledTextures[0], layer);
		BindSampler(template.Bindings.SampledSamplers[0], sampler);
		BindPush(template, technique, compositePush[..count], DrawListGeometry.KindImage);
		_encoder.SetScissor(new Mtl.ScissorRect(0, 0, (nuint)_scope.Width, (nuint)_scope.Height));
		_encoder.Draw(0, DrawListGeometry.CompositeQuadVertexCount, 1);
	}
}
