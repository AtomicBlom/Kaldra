using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The app's uploaded textures: each a shared-storage Metal texture (managed on an Intel or AMD Mac) holding its CPU-built
/// mip chain, written with <c>replaceRegion</c> until a frame that could sample it is submitted (nothing on the GPU reads it
/// yet) and by a blit after that. Apple GPUs share memory with the CPU, so a shared texture costs nothing to sample. Ids are
/// 1-based and never reused, so <c>default(Texture)</c> and a released texture's stale handle both fail rather than naming
/// another texture.
/// </summary>
internal sealed class MetalTextureStore(MtlDevice device) : IDisposable
{
	// How much of a blank texture is cleared at a time.
	private const int ClearedBytes = 1 << 20;

	private struct StoredTexture
	{
		public MtlTexture Texture;
		public bool Released;
		public int Width, Height, BytesPerTexel, MipLevels, Layers;
	}

	private readonly List<StoredTexture> _textures = [];

	// The textures there were when a frame was last submitted: any of them may be in it.
	private int _seen;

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
		var texture = Make(data.Width, data.Height, data.Format, data.MipsPerFace, data.LayerCount);
		// The levels run face by face, each face's whole chain before the next: a cube's slice is its face.
		for (var i = 0; i < data.Levels.Count; i++)
		{
			var level = data.Levels[i];
			texture.Texture.Replace(i % texture.MipLevels, i / texture.MipLevels, new TextureRegion(0, 0, level.Width, level.Height), level.Pixels, level.Width * texture.BytesPerTexel);
		}
		return Keep(texture);
	}

	/// <summary>Make a texture of one level with nothing in it. Metal doesn't promise a new texture's memory is zeroed, so it
	/// is cleared.</summary>
	public Texture CreateBlank(int width, int height, TextureFormat format)
	{
		var texture = Make(width, height, format, mipLevels: 1, layers: 1);
		var rowBytes = width * texture.BytesPerTexel;
		var most = Math.Clamp(ClearedBytes / rowBytes, 1, height);
		var nothing = new byte[most * rowBytes];
		for (var row = 0; row < height; row += most)
		{
			var rows = Math.Min(most, height - row);
			texture.Texture.Replace(0, 0, new TextureRegion(0, row, width, rows), nothing.AsSpan(0, rows * rowBytes), rowBytes);
		}
		return Keep(texture);
	}

	private StoredTexture Make(int width, int height, TextureFormat format, int mipLevels, int layers)
	{
		if (_textures.Count + 1 >= InspectableResource.DebugTextureBase)
			throw new MetalException($"This engine has minted {_textures.Count} texture ids, the most it can: ids are never reused.");

		var isCube = layers == 6;
		var descriptor = MtlTextureDescriptor.Create(isCube ? Mtl.TextureType.TypeCube : Mtl.TextureType.Type2D,
			MetalFormatMapping.ToMetal(format), width, height, Mtl.TextureUsage.ShaderRead, _storage);
		descriptor.SetMipLevels(mipLevels);
		var texture = device.NewTexture(descriptor);
		descriptor.Release();
		ObjC.SetLabel(texture.Handle, isCube ? "cube texture" : "texture");
		return new StoredTexture { Texture = texture, Width = width, Height = height, BytesPerTexel = format.BytesPerTexel, MipLevels = mipLevels, Layers = layers };
	}

	private Texture Keep(in StoredTexture texture)
	{
		_textures.Add(texture);
		return new Texture(_textures.Count, texture.Width, texture.Height);
	}

	public nint Handle(int textureId) => _textures[Slot(textureId)].Texture.Handle;

	/// <summary>A frame is going to the GPU, which may sample any texture there is.</summary>
	public void FrameSubmitted() => _seen = _textures.Count;

	/// <summary>
	/// Write part of the top level at once, if no frame submitted could sample the texture. Otherwise it has to wait its turn
	/// on the GPU's timeline (<see cref="EncodeWrite"/>). Throws if the texture can't take the update either way.
	/// </summary>
	/// <returns>Whether it was written.</returns>
	public bool TryWriteNow(int textureId, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var texture = _textures[Slot(textureId)];
		TextureUpdates.Check(textureId, texture.Width, texture.Height, texture.BytesPerTexel, texture.MipLevels, texture.Layers, region, texels.Length);
		if (textureId <= _seen)
			return false;
		texture.Texture.Replace(0, 0, region, texels, region.Width * texture.BytesPerTexel);
		return true;
	}

	/// <summary>Whether <paramref name="textureId"/> names a texture that has not been released.</summary>
	public bool IsLive(int textureId) => textureId >= 1 && textureId <= _textures.Count && !_textures[textureId - 1].Released;

	/// <summary>
	/// Copy part of the top level from <paramref name="buffer"/> at <paramref name="offset"/> into the texture, on the GPU's
	/// timeline: the blit is ordered after the frames already submitted that sample it, and before the passes after it.
	/// </summary>
	public void EncodeWrite(MtlBlitEncoder blit, int textureId, in TextureRegion region, nint buffer, int offset)
	{
		var texture = _textures[Slot(textureId)];
		blit.CopyToTexture(buffer, offset, region.Width * texture.BytesPerTexel, region, texture.Texture.Handle, 0, 0);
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
