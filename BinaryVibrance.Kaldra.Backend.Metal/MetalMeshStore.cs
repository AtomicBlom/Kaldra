using System.Runtime.InteropServices;

using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Animation;
using BinaryVibrance.Kaldra.Core.Geometry;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The app's meshes: a shared vertex buffer and a 32-bit index buffer each, made with their contents. Ids are 1-based
/// and never reused, as the texture store's are.
/// </summary>
internal sealed class MetalMeshStore(MtlDevice device) : IDisposable
{
	private struct StoredMesh
	{
		public MtlBuffer VertexBuffer;
		public MtlBuffer IndexBuffer;
		public int IndexCount;
		public int VertexCount;
		public bool Released;
	}

	private readonly List<StoredMesh> _meshes = [];

	private int Slot(int meshId)
	{
		if (meshId < 1 || meshId > _meshes.Count)
		{
			throw new MetalException(
				$"Mesh id {meshId} was not created by this engine ({(meshId == 0 ? "0 is default(Mesh), an unassigned handle" : $"only ids 1..{_meshes.Count} exist")}). " +
				"Meshes come from IEngine.CreateMesh / CreateMesh<T> / CreateSkinnedMesh.");
		}
		if (_meshes[meshId - 1].Released)
			throw new MetalException($"Mesh id {meshId} was released by IEngine.ReleaseMesh; its handle can no longer be drawn or released.");
		return meshId - 1;
	}

	public Mesh Create(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices) =>
		Create(MemoryMarshal.AsBytes(vertices), Marshal.SizeOf<Vertex>(), indices);

	public Mesh Create(ReadOnlySpan<byte> vertexData, int vertexStride, ReadOnlySpan<uint> indices)
	{
		var vertexCount = vertexStride > 0 ? vertexData.Length / vertexStride : 0;
		return Add(vertexData, indices, vertexCount);
	}

	public Mesh CreateSkinned(ReadOnlySpan<SkinnedVertex> vertices, ReadOnlySpan<uint> indices) =>
		Add(MemoryMarshal.AsBytes(vertices), indices, vertices.Length);

	private Mesh Add(ReadOnlySpan<byte> vertexData, ReadOnlySpan<uint> indices, int vertexCount)
	{
		var vertexBuffer = device.NewBuffer(vertexData, Mtl.ResourceOptions.StorageModeShared);
		var indexBuffer = device.NewBuffer(MemoryMarshal.AsBytes(indices), Mtl.ResourceOptions.StorageModeShared);
		ObjC.SetLabel(vertexBuffer.Handle, "mesh vertices");
		ObjC.SetLabel(indexBuffer.Handle, "mesh indices");
		_meshes.Add(new StoredMesh { VertexBuffer = vertexBuffer, IndexBuffer = indexBuffer, IndexCount = indices.Length, VertexCount = vertexCount });
		return new Mesh(_meshes.Count);
	}

	public (nint Vertex, nint Index, int IndexCount) Buffers(int meshId)
	{
		var mesh = _meshes[Slot(meshId)];
		return (mesh.VertexBuffer.Handle, mesh.IndexBuffer.Handle, mesh.IndexCount);
	}

	public int VertexCount(int meshId) => _meshes[Slot(meshId)].VertexCount;

	/// <summary>Release a mesh. A command buffer in flight that draws it holds its own references to its buffers.</summary>
	public void Release(int meshId)
	{
		var slot = Slot(meshId);
		_meshes[slot].VertexBuffer.Release();
		_meshes[slot].IndexBuffer.Release();
		_meshes[slot] = new StoredMesh { Released = true };
	}

	public void Dispose()
	{
		foreach (var mesh in _meshes)
		{
			if (mesh.Released)
				continue;
			mesh.VertexBuffer.Release();
			mesh.IndexBuffer.Release();
		}
		_meshes.Clear();
	}
}
