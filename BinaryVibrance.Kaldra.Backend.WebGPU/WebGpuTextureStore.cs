using System.Runtime.InteropServices;
using System.Runtime.Versioning;

using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.WebGPU;

/// <summary>
/// Owns app-uploaded sampled textures: a GPU texture with its full (CPU-generated) mip chain, uploaded once at
/// creation via <c>queue.writeTexture</c> (no 256-byte row constraint, unlike a texture→buffer copy). The mips
/// come pre-built and byte-identical across backends from <see cref="TextureData"/>, so this store only uploads
/// them. A material bundles their handles and the draw path resolves them to the views a bind group samples. A
/// texture lives until teardown or until the app releases it.
/// </summary>
[SupportedOSPlatform("browser")]
internal sealed class WebGpuTextureStore(WebGpuHandleAllocator handles) : IDisposable
{
	private struct StoredTexture
	{
		public int Texture;
		public int View;
		public bool Released; // the id's slot after IEngine.ReleaseTexture: no handles, and Slot refuses it

		// What it was created as, which an update is held to
		public TextureDescriptor Descriptor;
	}

	private const int PieceBytes = 4 << 20;

	private readonly List<StoredTexture> _textures = [];

	/// <summary>
	/// Resolve a <see cref="Texture.Id"/> to its slot in the store. Ids are 1-based so <c>default(Texture)</c> (id 0) is
	/// never a live handle: sampling an unassigned <see cref="Texture"/> field fails here instead of silently binding
	/// whichever texture was uploaded first. A released texture keeps its slot, emptied, so its stale handle fails here
	/// too — which matters more here than on the native backends, because the view handle it held is recycled.
	/// </summary>
	private int Slot(int textureId)
	{
		if (textureId < 1 || textureId > _textures.Count)
		{
			throw new WebGpuException(
				$"Texture id {textureId} was not created by this engine ({(textureId == 0 ? "0 is default(Texture), an unassigned handle" : $"only ids 1..{_textures.Count} exist")}). " +
				"Textures come from IEngine.CreateTexture / CreateTextureAsync.");
		}
		if (_textures[textureId - 1].Released)
			throw new WebGpuException($"Texture id {textureId} was released by IEngine.ReleaseTexture; its handle can no longer be sampled or released.");
		return textureId - 1;
	}

	/// <summary>Upload a texture + its mip chain and return a handle a material can bundle.</summary>
	public Texture Create(TextureData data)
	{
		var texture = Make(data.Descriptor);
		for (var i = 0; i < data.Levels.Count; i++)
		{
			var (level, region) = TextureUpdates.PlaceOf(data.Descriptor, i);
			WriteImages(texture.Texture, level, region, data.Levels[i].Pixels);
		}
		return Keep(texture);
	}

	/// <summary>Make a texture with nothing in it, and return its handle. WebGPU reads what was never written as zero, so there
	/// is nothing to clear.</summary>
	public Texture CreateBlank(in TextureDescriptor descriptor) => Keep(Make(descriptor));

	private StoredTexture Make(in TextureDescriptor descriptor)
	{
		// Ids are never reused, and from DebugTextureBase up they name graph resources instead; refuse before allocating.
		if (_textures.Count + 1 >= InspectableResource.DebugTextureBase)
		{
			throw new WebGpuException(
				$"This engine has minted {_textures.Count} texture ids, the most it can: ids are never reused, so that a released " +
				$"texture's stale handle fails rather than naming its successor, and ids from {InspectableResource.DebugTextureBase} " +
				"up name graph resources for the resource viewer.");
		}

		var dimension = descriptor.Shape switch
		{
			TextureShape.Flat => WebGpuBindingModel.ViewDimensionFlat,
			TextureShape.Array => WebGpuBindingModel.ViewDimensionArray,
			TextureShape.Cube => WebGpuBindingModel.ViewDimensionCube,
			TextureShape.Volume => WebGpuBindingModel.ViewDimensionVolume,
			_ => throw new WebGpuException($"No WebGPU view dimension for a {descriptor.Shape} texture."),
		};
		var isVolume = descriptor.Shape == TextureShape.Volume;
		var formatId = WebGpuFormatMapping.ToWebGpu(descriptor.Format);
		var texture = handles.Allocate(WebGpuHandleAllocator.Textures);
		WebGpuInterop.CreateTexture(texture, isVolume, descriptor.Width, descriptor.Height, isVolume ? descriptor.Depth : descriptor.Layers, descriptor.MipLevels, formatId,
			WebGpuStateMapping.TextureBinding | WebGpuStateMapping.TextureCopyDst, sampleCount: 1, "texture");
		var view = handles.Allocate(WebGpuHandleAllocator.Views);
		WebGpuInterop.CreateTextureView(view, texture, formatId, dimension, baseMip: 0, descriptor.MipLevels, "texture");

		return new StoredTexture
		{
			Texture = texture,
			View = view,
			Descriptor = descriptor,
		};
	}

	private Texture Keep(in StoredTexture texture)
	{
		_textures.Add(texture);
		return new Texture(_textures.Count, texture.Descriptor);
	}

	// Write tightly packed texels into part of a level, a layer or a slice at a time. WebGPU has one coordinate for either.
	private static void WriteImages(int texture, int mip, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var imageBytes = texels.Length / region.Depth;
		for (var i = 0; i < region.Depth; i++)
			WriteRows(texture, mip, region.Z + i, region, texels.Slice(i * imageBytes, imageBytes));
	}

	// Write one image so many rows at a time: the page copies each piece out of the runtime's memory before the browser
	// takes it, and a big image in one piece would be a second one that size.
	private static void WriteRows(int texture, int mip, int z, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var rowBytes = texels.Length / region.Height;
		var most = Math.Max(1, PieceBytes / rowBytes);
		// The interop takes a writable span for its memory view; the page only reads it.
		var bytes = MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(texels), texels.Length);
		for (var row = 0; row < region.Height; row += most)
		{
			var rows = Math.Min(most, region.Height - row);
			WebGpuInterop.WriteTexture(texture, mip, region.X, region.Y + row, z, region.Width, rows, rowBytes, bytes.Slice(row * rowBytes, rows * rowBytes));
		}
	}

	/// <summary>The sampled view handle of an uploaded texture.</summary>
	public int View(int textureId) => _textures[Slot(textureId)].View;

	/// <summary>What a live texture was created as.</summary>
	public TextureDescriptor DescriptorOf(int textureId) => _textures[Slot(textureId)].Descriptor;

	/// <summary>
	/// Write <paramref name="texels"/> into part of one level of a texture in place with <c>queue.writeTexture</c>, which the queue orders
	/// after every command buffer already submitted and before the next: frames in flight keep sampling what they had, and the
	/// next frame samples the new texels. The texture and its view stay, so every bind group naming them does too.
	/// </summary>
	public void Write(int textureId, int level, in TextureRegion region, ReadOnlySpan<byte> texels) =>
		WriteImages(_textures[Slot(textureId)].Texture, level, region, texels);

	/// <summary>
	/// Release a texture: its id stops resolving and its handles are released at once, which destroys the texture.
	/// WebGPU defines <c>destroy()</c> on a texture that submitted work still reads as taking effect once that work
	/// completes, and <c>queue.writeTexture</c> is ordered ahead of later submissions, so unlike the native backends
	/// nothing here has to wait for frames in flight. The view handle goes back to the allocator, which gives it to the
	/// next view created — so whatever is keyed by it must already have been evicted.
	/// </summary>
	public void Release(int textureId)
	{
		var slot = Slot(textureId);
		handles.Release(WebGpuHandleAllocator.Views, _textures[slot].View);
		handles.Release(WebGpuHandleAllocator.Textures, _textures[slot].Texture);
		_textures[slot] = new StoredTexture { Released = true };
	}

	public void Dispose()
	{
		foreach (var texture in _textures)
		{
			if (texture.Released)
				continue;
			handles.Release(WebGpuHandleAllocator.Views, texture.View);
			handles.Release(WebGpuHandleAllocator.Textures, texture.Texture);
		}
		_textures.Clear();
	}
}
