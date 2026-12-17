using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The app's uploaded textures: each a shared-storage Metal texture holding its CPU-built mip chain, written with
/// <c>replaceRegion</c>. Apple GPUs share memory with the CPU, so a shared texture costs nothing to sample. Ids are
/// 1-based and never reused, so <c>default(Texture)</c> and a released texture's stale handle both fail rather than
/// naming another texture.
/// </summary>
internal sealed class MetalTextureStore(MtlDevice device) : IDisposable
{
	private struct StoredTexture
	{
		public MtlTexture Texture;
		public bool Released;
		public int Width, Height, BytesPerTexel, MipLevels;
	}

	private readonly List<StoredTexture> _textures = [];

	private int Slot(int textureId)
	{
		if (textureId < 1 || textureId > _textures.Count)
		{
			throw new MetalException(
				$"Texture id {textureId} was not created by this engine ({(textureId == 0 ? "0 is default(Texture), an unassigned handle" : $"only ids 1..{_textures.Count} exist")}). " +
				"Textures come from IEngine.CreateTexture / CreateTextureAsync.");
		}
		if (_textures[textureId - 1].Released)
			throw new MetalException($"Texture id {textureId} was released by IEngine.ReleaseTexture; its handle can no longer be sampled or released.");
		return textureId - 1;
	}

	public Texture Create(TextureData data)
	{
		if (_textures.Count + 1 >= InspectableResource.DebugTextureBase)
			throw new MetalException($"This engine has minted {_textures.Count} texture ids, the most it can: ids are never reused.");

		var bytesPerTexel = MetalFormatMapping.BytesPerTexel(data.Format);
		var mipCount = data.MipsPerFace;
		var descriptor = MtlTextureDescriptor.Create(data.IsCube ? Mtl.TextureType.TypeCube : Mtl.TextureType.Type2D,
			MetalFormatMapping.ToMetal(data.Format), data.Width, data.Height, Mtl.TextureUsage.ShaderRead, Mtl.StorageMode.Shared);
		descriptor.SetMipLevels(mipCount);
		var texture = device.NewTexture(descriptor);
		descriptor.Release();
		ObjC.SetLabel(texture.Handle, data.IsCube ? "cube texture" : "texture");

		// The levels run face by face, each face's whole chain before the next: a cube's slice is its face.
		for (var layer = 0; layer < data.LayerCount; layer++)
		{
			for (var mip = 0; mip < mipCount; mip++)
			{
				var level = data.Levels[layer * mipCount + mip];
				texture.Replace(mip, layer, level.Width, level.Height, level.Pixels, level.Width * bytesPerTexel);
			}
		}

		_textures.Add(new StoredTexture { Texture = texture, Width = data.Width, Height = data.Height, BytesPerTexel = bytesPerTexel, MipLevels = mipCount });
		return new Texture(_textures.Count, data.Width, data.Height);
	}

	public nint Handle(int textureId) => _textures[Slot(textureId)].Texture.Handle;

	/// <summary>
	/// Write the top level of a texture in place. <c>replaceRegion</c> is not ordered with the GPU, so a frame still in
	/// flight that samples this texture may see the new texels; the engine waits for its frames before calling this.
	/// </summary>
	public void Write(int textureId, ReadOnlySpan<byte> texels)
	{
		var texture = _textures[Slot(textureId)];
		TextureUpdates.Check(textureId, texture.Width, texture.Height, texture.BytesPerTexel, texture.MipLevels, 1, texels.Length);
		texture.Texture.Replace(0, 0, texture.Width, texture.Height, texels, texture.Width * texture.BytesPerTexel);
	}

	/// <summary>Release a texture. A command buffer in flight that samples it holds its own reference, so Metal frees it
	/// once that work completes.</summary>
	public void Release(int textureId)
	{
		var slot = Slot(textureId);
		_textures[slot].Texture.Release();
		_textures[slot] = new StoredTexture { Released = true };
	}

	public void Dispose()
	{
		foreach (var texture in _textures)
			if (!texture.Released)
				texture.Texture.Release();
		_textures.Clear();
	}
}
