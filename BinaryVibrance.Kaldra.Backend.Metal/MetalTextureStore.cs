using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The app's uploaded textures: each a shared-storage Metal texture (managed on an Intel or AMD Mac) holding its CPU-built
/// mip chain, written with <c>replaceRegion</c> when it is made (nothing on the GPU reads it yet) and by a blit when it is
/// updated. Apple GPUs share memory with the CPU, so a shared texture costs nothing to sample. Ids are 1-based and never
/// reused, so <c>default(Texture)</c> and a released texture's stale handle both fail rather than naming another texture.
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

	// A Mac with an Intel or AMD GPU (one outside the Apple7 family) takes no shared texture, so there each is managed:
	// Metal keeps the CPU's copy and the GPU's in step, and replaceRegion and the update blits work on it alike.
	private readonly Mtl.StorageMode _storage = OperatingSystem.IsMacOS() && !device.SupportsFamily(Mtl.GpuFamily.Apple7)
		? Mtl.StorageMode.Managed
		: Mtl.StorageMode.Shared;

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
			MetalFormatMapping.ToMetal(data.Format), data.Width, data.Height, Mtl.TextureUsage.ShaderRead, _storage);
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

	/// <summary>Throw unless <paramref name="length"/> bytes are a whole top level of the texture.</summary>
	public void CheckWrite(int textureId, int length)
	{
		var texture = _textures[Slot(textureId)];
		TextureUpdates.Check(textureId, texture.Width, texture.Height, texture.BytesPerTexel, texture.MipLevels, 1, length);
	}

	/// <summary>Whether <paramref name="textureId"/> names a texture that has not been released.</summary>
	public bool IsLive(int textureId) => textureId >= 1 && textureId <= _textures.Count && !_textures[textureId - 1].Released;

	/// <summary>
	/// Copy a whole top level from <paramref name="buffer"/> at <paramref name="offset"/> into the texture, on the GPU's
	/// timeline: the blit is ordered after the frames already submitted that sample it, and before the passes after it.
	/// </summary>
	public void EncodeWrite(MtlBlitEncoder blit, int textureId, nint buffer, int offset)
	{
		var texture = _textures[Slot(textureId)];
		blit.CopyToTexture(buffer, offset, texture.Width * texture.BytesPerTexel, texture.Width, texture.Height, texture.Texture.Handle, 0, 0);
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
