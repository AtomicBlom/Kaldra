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

		// What it was created as, which an update is held to
		public TextureDescriptor Descriptor;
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
		var texture = Make(data.Descriptor);
		for (var i = 0; i < data.Levels.Count; i++)
		{
			var (level, region) = TextureUpdates.PlaceOf(data.Descriptor, i);
			Replace(texture, level, region, data.Levels[i].Pixels);
		}
		return Keep(texture);
	}

	/// <summary>Make a texture with nothing in it. Metal doesn't promise a new texture's memory is zeroed, so every level of it
	/// is cleared.</summary>
	public Texture CreateBlank(in TextureDescriptor descriptor)
	{
		var texture = Make(descriptor);
		// The largest level's rows are the longest, so what clears it clears the rest
		var most = Math.Clamp(ClearedBytes / (descriptor.Width * descriptor.Format.BytesPerTexel), 1, descriptor.Height);
		var nothing = new byte[most * descriptor.Width * descriptor.Format.BytesPerTexel];
		for (var level = 0; level < descriptor.MipLevels; level++)
		{
			var (width, height, depth) = descriptor.SizeAt(level);
			// A volume has one layer and the rest one slice, so this is every image of the level
			for (var z = 0; z < depth * descriptor.Layers; z++)
				for (var row = 0; row < height; row += most)
				{
					var rows = Math.Min(most, height - row);
					Replace(texture, level, new TextureRegion(0, row, width, rows, z), nothing.AsSpan(0, rows * width * descriptor.Format.BytesPerTexel));
				}
		}
		return Keep(texture);
	}

	// Where a region's image z is in a texture: Metal counts a layer or a face as a slice, and a volume's slices as depth.
	private static (int Slice, int Z) PlaceOf(in TextureDescriptor texture, int z) => texture.Shape == TextureShape.Volume ? (0, z) : (z, 0);

	// Write part of one level from the CPU, a layer or a slice at a time.
	private static void Replace(in StoredTexture texture, int level, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var imageBytes = texels.Length / region.Depth;
		for (var i = 0; i < region.Depth; i++)
		{
			var (slice, z) = PlaceOf(texture.Descriptor, region.Z + i);
			texture.Texture.Replace(level, slice, z, region, texels.Slice(i * imageBytes, imageBytes), region.Width * texture.Descriptor.Format.BytesPerTexel);
		}
	}

	private StoredTexture Make(in TextureDescriptor description)
	{
		if (_textures.Count + 1 >= InspectableResource.DebugTextureBase)
			throw new MetalException($"This engine has minted {_textures.Count} texture ids, the most it can: ids are never reused.");

		var (type, label) = description.Shape switch
		{
			TextureShape.Flat => (Mtl.TextureType.Type2D, "texture"),
			TextureShape.Array => (Mtl.TextureType.Type2DArray, "array texture"),
			TextureShape.Cube => (Mtl.TextureType.TypeCube, "cube texture"),
			TextureShape.Volume => (Mtl.TextureType.Type3D, "volume texture"),
			_ => throw new MetalException($"No Metal texture type for a {description.Shape} texture."),
		};
		var descriptor = MtlTextureDescriptor.Create(type, MetalFormatMapping.ToMetal(description.Format), description.Width, description.Height, Mtl.TextureUsage.ShaderRead, _storage);
		descriptor.SetMipLevels(description.MipLevels);
		// Only an array has an array length: a cube's six faces are part of its type, and Metal refuses to be told them
		if (description.Shape == TextureShape.Array)
			descriptor.SetArrayLength(description.Layers);
		descriptor.SetDepth(description.Depth);
		var texture = device.NewTexture(descriptor);
		descriptor.Release();
		ObjC.SetLabel(texture.Handle, label);
		return new StoredTexture { Texture = texture, Descriptor = description };
	}

	private Texture Keep(in StoredTexture texture)
	{
		_textures.Add(texture);
		return new Texture(_textures.Count, texture.Descriptor);
	}

	/// <summary>What a live texture was created as.</summary>
	public TextureDescriptor DescriptorOf(int textureId) => _textures[Slot(textureId)].Descriptor;

	public nint Handle(int textureId) => _textures[Slot(textureId)].Texture.Handle;

	/// <summary>A frame is going to the GPU, which may sample any texture there is.</summary>
	public void FrameSubmitted() => _seen = _textures.Count;

	/// <summary>
	/// Write part of a level at once, if no frame submitted could sample the texture. Otherwise it has to wait its turn on the
	/// GPU's timeline (<see cref="EncodeWrite"/>).
	/// </summary>
	/// <returns>Whether it was written.</returns>
	public bool TryWriteNow(int textureId, int level, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var texture = _textures[Slot(textureId)];
		if (textureId <= _seen)
			return false;
		Replace(texture, level, region, texels);
		return true;
	}

	/// <summary>Whether <paramref name="textureId"/> names a texture that has not been released.</summary>
	public bool IsLive(int textureId) => textureId >= 1 && textureId <= _textures.Count && !_textures[textureId - 1].Released;

	/// <summary>
	/// Copy part of a level from <paramref name="buffer"/> at <paramref name="offset"/> into the texture, on the GPU's
	/// timeline: the blit is ordered after the frames already submitted that sample it, and before the passes after it.
	/// </summary>
	public void EncodeWrite(MtlBlitEncoder blit, int textureId, int level, in TextureRegion region, nint buffer, int offset)
	{
		var texture = _textures[Slot(textureId)];
		var rowBytes = region.Width * texture.Descriptor.Format.BytesPerTexel;
		for (var i = 0; i < region.Depth; i++)
		{
			var (slice, z) = PlaceOf(texture.Descriptor, region.Z + i);
			blit.CopyToTexture(buffer, offset + i * rowBytes * region.Height, rowBytes, region, texture.Texture.Handle, slice, z, level);
		}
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
