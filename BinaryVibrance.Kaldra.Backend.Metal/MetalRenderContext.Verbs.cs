using System.Numerics;
using System.Runtime.InteropServices;

using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;

namespace BinaryVibrance.Kaldra.Backend.Metal;

internal sealed partial class MetalRenderContext
{
	public void FullScreen(string technique, params ReadOnlySpan<ResourceHandle> inputs) => FullScreen(technique, default, inputs);

	public void FullScreen(string technique, ReadOnlySpan<float> push, params ReadOnlySpan<ResourceHandle> inputs)
	{
		var template = engine.Template(technique);
		validation.FullScreen(technique, inputs);
		SetPipeline(technique, template);

		var transients = engine.Transients;
		Span<nint> textures = stackalloc nint[inputs.Length];
		for (var i = 0; i < inputs.Length; i++)
			textures[i] = transients.SampledTexture(inputs[i].Id);
		BindSampled(template, textures);
		BindReadStorage(template, technique);
		// The floats fill the technique's push block; a technique whose per-draw block is a constant buffer too large for
		// the push channel (a cascade's matrices) takes the same bytes there. A technique declares one or the other.
		BindUniforms(template, MemoryMarshal.AsBytes(push), default);
		BindPush(template, technique, push);
		_encoder.Draw(0, 3, 1); // three fabricated vertices cover the target; no vertex buffer
	}

	public void Draw(in DrawCall call)
	{
		var template = engine.Template(call.Technique);
		validation.Draw(call);
		SetPipeline(call.Technique, template);

		// Sampled inputs come from a material's textures or the pass's sampled graph resources, never both.
		var count = template.SampleCount;
		Span<nint> textures = stackalloc nint[count];
		var material = ReadOnlySpan<byte>.Empty;
		if (call.Material is { } mat)
		{
			// A material draw binds no storage buffers, on every backend.
			if (template.Bindings.StorageBuffers.Length > 0)
				throw new MetalException($"Technique '{call.Technique}' reads a storage buffer and draws with a material; a material draw binds no storage buffers.");
			engine.ValidateMaterial(mat, call.Technique);
			var ids = engine.MaterialTextures(mat.Id);
			for (var i = 0; i < count; i++)
				textures[i] = engine.TextureHandle(ids[i]);
			material = engine.MaterialParameters(mat.Id);
		}
		else
		{
			var transients = engine.Transients;
			for (var i = 0; i < count && i < call.Sampled.Length; i++)
				textures[i] = transients.SampledTexture(call.Sampled[i].Id);
			BindReadStorage(template, call.Technique);
		}
		BindSampled(template, textures);
		BindUniforms(template, call.Uniforms, material);
		RecordGeometry(call, template);
	}

	// The geometry half of a draw: a mesh, a skinned mesh's GPU-written vertices, instances from the GPU, from a stored
	// buffer or from the CPU, counts the GPU reads itself, or instances whose vertices the shader makes from the index.
	private void RecordGeometry(in DrawCall call, MetalTechniqueTemplate template)
	{
		var meshes = engine.Meshes;
		var transients = engine.Transients;
		var instanceStride = template.Instance?.Stride ?? 0;

		if (call.Instances.IndirectBuffer is { } args)
		{
			var (vertices, indices, _) = meshes.Buffers(validation.RequireMesh(call).Id);
			BindStream(template.VertexBufferIndex, vertices, 0, call.Technique);
			_encoder.DrawIndexedIndirect(Mtl.IndexType.UInt32, indices, 0, transients.Buffer(args.Id, _slot), call.Instances.IndirectOffset);
			return;
		}

		if (call.Instances.IsEmpty)
		{
			var meshId = validation.RequireMesh(call).Id;
			var (vertices, indices, indexCount) = meshes.Buffers(meshId);
			if (call.SkinnedVertices is { } skinned)
			{
				BindStream(template.VertexBufferIndex, transients.Buffer(skinned.Id, _slot), 0, call.Technique);
				_encoder.DrawIndexed(indexCount, Mtl.IndexType.UInt32, indices, 0, 1, 0, 0);
				return;
			}
			BindStream(template.VertexBufferIndex, vertices, 0, call.Technique);
			DrawIndexed(meshId, indices, indexCount, call.Indices, 1);
			return;
		}

		nint instanceBuffer;
		int instanceOffset;
		if (call.Instances.GpuBuffer is { } gpu)
		{
			gpu.CheckInstanceStride(instanceStride, call.Technique);
			(instanceBuffer, instanceOffset) = (transients.Buffer(gpu.Id, _slot), 0);
			if (call.Mesh is null)
			{
				// The GPU buffer is the per-instance stream, and the shader makes each instance's vertices from the vertex
				// index (the GPU particles).
				BindStream(template.InstanceBufferIndex, instanceBuffer, 0, call.Technique);
				_encoder.Draw(0, call.VertexCount, call.Instances.Count);
				return;
			}
		}
		else if (call.Instances.StaticBuffer is { } stored)
		{
			// Instances uploaded once: the stored buffer itself, from the draw's first instance.
			stored.CheckInstanceStride(instanceStride, call.Technique);
			(instanceBuffer, instanceOffset) = (meshes.Buffers(stored.Storage.Id).Vertex, checked((int)((long)call.Instances.StaticFirst * stored.Stride)));
		}
		else
		{
			if (call.Instances.CpuData.IsEmpty)
				return;
			(instanceBuffer, instanceOffset) = engine.Uploads.Write(call.Instances.CpuData);
		}

		var id = validation.RequireMesh(call).Id;
		var (meshVertices, meshIndices, meshIndexCount) = meshes.Buffers(id);
		BindStream(template.VertexBufferIndex, meshVertices, 0, call.Technique);
		BindStream(template.InstanceBufferIndex, instanceBuffer, instanceOffset, call.Technique);
		DrawIndexed(id, meshIndices, meshIndexCount, call.Indices, call.Instances.Count);
	}

	private void BindStream(int index, nint buffer, int offset, string technique)
	{
		if (index < 0)
			throw new MetalException($"Technique '{technique}' declares no vertex stream for the buffer its draw supplies.");
		_encoder.SetVertexBuffer(buffer, offset, index);
	}

	// A range of (0, 0, 0) is the whole mesh. Any other is held to the index buffer, since reading past its end is
	// undefined behaviour no backend reports.
	private void DrawIndexed(int meshId, nint indices, int indexCount, in DrawCall.IndexRange range, int instances)
	{
		var (first, count, baseVertex) = (0, indexCount, 0);
		if (!range.IsEmpty)
		{
			if ((long)range.FirstIndex + range.IndexCount > indexCount)
			{
				throw new InvalidOperationException(
					$"Draw asks for indices {range.FirstIndex}..{range.FirstIndex + range.IndexCount} of mesh {meshId}, " +
					$"which holds {indexCount}. The range and the mesh must come from the same geometry.");
			}
			(first, count, baseVertex) = (range.FirstIndex, range.IndexCount, range.BaseVertex);
		}
		_encoder.DrawIndexed(count, Mtl.IndexType.UInt32, indices, first * sizeof(uint), instances, baseVertex, 0);
	}

	public void Dispatch(string technique, (uint X, uint Y, uint Z) groups, ReadOnlySpan<float> push, ReadOnlySpan<ResourceHandle> sampled, ReadOnlySpan<ResourceHandle> storage)
	{
		var template = BeginDispatch(technique);
		validation.Dispatch(technique, sampled, storage);
		var bindings = template.Bindings;
		var transients = engine.Transients;

		Span<nint> textures = stackalloc nint[sampled.Length];
		for (var i = 0; i < sampled.Length; i++)
			textures[i] = transients.SampledTexture(sampled[i].Id);
		BindSampled(template, textures);

		// The dispatch's storage by each handle's kind: its images in order into the image slots, its buffers in order into
		// the read-write buffer slots. The read-only buffer slots take the pass's .Reads storage in order, as a draw's do.
		var nextImage = 0;
		var writtenCount = 0;
		Span<int> written = stackalloc int[storage.Length];
		foreach (var handle in storage)
		{
			if (handle.Kind == ResourceKind.Buffer)
			{
				written[writtenCount++] = handle.Id;
				continue;
			}
			if (nextImage >= bindings.StorageImages.Length)
				throw new MetalException($"Compute technique '{technique}' declares {bindings.StorageImages.Length} storage image(s) but its dispatch supplies more.");
			BindTexture(bindings.StorageImages[nextImage++], transients.Texture(handle.Id).Texture.Handle);
		}

		// The constant buffers the technique declares take the pass's .Reads Constants in order, as on the other backends.
		// One the pass doesn't read would be bound to zeros, so the dispatch is refused instead.
		if (bindings.UniformBuffers.Length > _constantsCount)
			throw new InvalidOperationException($"Metal: compute technique '{technique}' declares {bindings.UniformBuffers.Length} constant buffer(s) but its pass .Reads {_constantsCount}; the pass must .Reads each one the technique reads.");
		var readOnly = 0;
		for (var b = 0; b < bindings.StorageBuffers.Length; b++)
			if (bindings.StorageBufferReadOnly[b])
				readOnly++;
		if (readOnly > _storageCount)
			throw new InvalidOperationException($"Metal: compute technique '{technique}' declares {readOnly} read-only storage buffer(s) but its pass .Reads {_storageCount}; the pass must .Reads each one the technique reads.");
		if (readOnly > 0)
			template.Reflected.CheckPassStorage(technique, _pass!, readOnlyOnly: true);
		template.Reflected.CheckDispatchStorage(technique, storage);
		int nextWritten = 0, nextRead = 0;
		for (var b = 0; b < bindings.StorageBuffers.Length; b++)
		{
			nint buffer;
			if (bindings.StorageBufferReadOnly[b])
				buffer = transients.Buffer(_storageIds[nextRead++], _slot);
			else if (nextWritten < writtenCount)
				buffer = transients.Buffer(written[nextWritten++], _slot);
			else
				throw new MetalException($"Compute technique '{technique}' declares {bindings.StorageBuffers.Length - readOnly} read-write storage buffer(s) but its dispatch supplies {writtenCount}.");
			BindBuffer(bindings.StorageBuffers[b], buffer, 0);
		}

		BindUniforms(template, default, default);
		BindPush(template, technique, push);
		_compute.Dispatch(new Mtl.Size(groups.X, groups.Y, groups.Z), template.ThreadsPerGroup);
	}

	/// <summary>
	/// Pre-skin a mesh's bind-pose vertices by the bone palette into <paramref name="output"/>, one thread per vertex. The
	/// kernel's three storage buffers, in order, take the bind pose (the mesh's own vertex buffer), the palette (this
	/// frame's uploads) and the output (the buffer the pass writes); the vertex count rides the push block as a float.
	/// </summary>
	public void DispatchSkin(string technique, Mesh skinnedMesh, ReadOnlySpan<Matrix4x4> palette, BufferHandle output, int vertexCount)
	{
		if (vertexCount <= 0 || palette.Length == 0)
			return;
		var template = BeginDispatch(technique);
		var storage = template.Bindings.StorageBuffers;
		if (storage.Length != 3)
			throw new MetalException($"Skinning technique '{technique}' declares {storage.Length} storage buffer(s); it reads the bind pose and the palette and writes the output.");

		var (paletteBuffer, paletteOffset) = engine.Uploads.Write(MemoryMarshal.AsBytes(palette));
		BindBuffer(storage[0], engine.Meshes.Buffers(skinnedMesh.Id).Vertex, 0);
		BindBuffer(storage[1], paletteBuffer, paletteOffset);
		BindBuffer(storage[2], engine.Transients.Buffer(output.Id, _slot), 0);
		Span<float> push = [vertexCount];
		BindPush(template, technique, push);

		var width = (int)template.ThreadsPerGroup.Width;
		_compute.Dispatch(new Mtl.Size((nuint)((vertexCount + width - 1) / width), 1, 1), template.ThreadsPerGroup);
	}

	private MetalTechniqueTemplate BeginDispatch(string technique)
	{
		var template = engine.Template(technique);
		if (_compute.Handle == 0)
			throw new MetalException($"Compute technique '{technique}' is dispatched outside a compute pass.");
		if (template.ComputePipeline == 0)
			throw new MetalException($"Technique '{technique}' is not a compute technique; it is drawn, not dispatched.");
		_compute.SetPipeline(template.ComputePipeline);
		return template;
	}
}
