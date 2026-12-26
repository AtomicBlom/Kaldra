using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;
using Silk.NET.Vulkan;
using VMASharp;
using Buffer = Silk.NET.Vulkan.Buffer;
using VkFormat = Silk.NET.Vulkan.Format;

namespace BinaryVibrance.Kaldra.Backend.Vulkan;

/// <summary>
/// Owns GPU-resident textures: device-local sampled images with a full mip chain, uploaded once via a
/// host-visible staging copy (the texture counterpart of <see cref="VulkanMeshStore"/>). The
/// app builds textures up front through the engine and gets back an opaque <see cref="Texture"/> handle; a
/// material draw resolves the handle to its image view and binds it as a combined image sampler. Mip levels
/// arrive pre-built on the CPU in <see cref="TextureData"/>, so the store just uploads each level — no GPU
/// blit/mip-gen, and byte-identical mips across backends. Images are freed on teardown or, when the app releases one,
/// once no frame in flight can read it.
/// </summary>
internal sealed unsafe class VulkanTextureStore : IDisposable
{
	private struct StoredTexture
	{
		public Image Image;
		public Allocation Allocation;
		public ImageView View;
		public bool Released; // the id's slot after IEngine.ReleaseTexture: no image, and Slot refuses it

		// Its shape, which an update is held to (TextureUpdates.Check).
		public int Width, Height, BytesPerTexel;
		public uint MipLevels, Layers;
	}

	private readonly VulkanContext _ctx;
	private readonly Vk _vk;
	private readonly VulkanMemoryAllocator _allocator;
	private readonly VulkanUploadBatch _uploads;
	private readonly List<StoredTexture> _textures = [];
	// Released textures whose images a frame in flight (or a pending upload) may still read, each with the last frame
	// that can.
	private readonly List<(StoredTexture Texture, ulong LastReadingFrame)> _releasing = [];

	public VulkanTextureStore(VulkanContext ctx, VulkanMemoryAllocator allocator, VulkanUploadBatch uploads)
	{
		_ctx = ctx;
		_vk = ctx.Vk;
		_allocator = allocator;
		_uploads = uploads;
	}

	/// <summary>
	/// Resolve a <see cref="Texture.Id"/> to its slot in the store. Ids are 1-based so <c>default(Texture)</c> (id 0) is
	/// never a live handle: sampling an unassigned <see cref="Texture"/> field fails here instead of silently binding
	/// whichever texture was uploaded first. A released texture keeps its slot, emptied, so its stale handle fails here
	/// too.
	/// </summary>
	private int Slot(int textureId)
	{
		if (textureId < 1 || textureId > _textures.Count)
		{
			throw new VulkanException(
				$"Texture id {textureId} was not created by this engine ({(textureId == 0 ? "0 is default(Texture), an unassigned handle" : $"only ids 1..{_textures.Count} exist")}). " +
				"Textures come from IEngine.CreateTexture / CreateTextureAsync.");
		}
		if (_textures[textureId - 1].Released)
			throw new VulkanException($"Texture id {textureId} was released by IEngine.ReleaseTexture; its handle can no longer be sampled or released.");
		return textureId - 1;
	}

	/// <summary>Upload a texture + its mip chain and return a handle a material can bundle.</summary>
	public Texture Create(TextureData data)
	{
		// A cube map is six array layers created CUBE_COMPATIBLE and viewed as a cube; a 2D texture is one layer.
		// MipsPerFace is the per-layer mip count (== Levels.Count for a 2D image, since it has one layer).
		var texture = MakeImage(data.Width, data.Height, data.Format, (uint)data.MipsPerFace, (uint)data.LayerCount);

		// Recorded into the shared upload batch rather than a command buffer of its own: the transition to
		// ShaderReadOnly at the end is what orders these copies before any later-submitted draw that samples the
		// texture, so nothing has to wait here.
		OpenNew(texture);
		for (var i = 0; i < data.Levels.Count; i++)
		{
			// Face-major (Levels[face*mipsPerFace + mip]); a 2D image is one layer, so this is its plain mip chain.
			var level = data.Levels[i];
			CopyRows(texture.Image, (uint)i % texture.MipLevels, (uint)i / texture.MipLevels, new TextureRegion(0, 0, level.Width, level.Height), level.Pixels);
		}
		Close(texture);
		return Keep(texture);
	}

	/// <summary>Make a texture of one level with nothing in it, and return its handle. Vulkan leaves an image's first contents
	/// undefined, so it is cleared.</summary>
	public Texture CreateBlank(int width, int height, TextureFormat format)
	{
		var texture = MakeImage(width, height, format, mipLevels: 1, layers: 1);
		var range = WholeOf(texture);
		ClearColorValue nothing = default;
		OpenNew(texture);
		_vk.CmdClearColorImage(_uploads.Recorder(), texture.Image, ImageLayout.TransferDstOptimal, in nothing, 1, in range);
		Close(texture);
		return Keep(texture);
	}

	/// <summary>The sampled image view a material binding points at.</summary>
	public ImageView View(int textureId) => _textures[Slot(textureId)].View;

	/// <summary>
	/// Copy <paramref name="texels"/> into part of a texture's image in place, through the upload batch, ahead of the next
	/// frame. The image is not replaced, so its view, and every set naming it, stays.
	/// <para>
	/// Frames already submitted may still sample the image, and an update before this one may still be writing it. Queue
	/// order answers both rather than a wait: the copy starts with a barrier whose first scope is every earlier command on
	/// the queue, so the GPU finishes those first.
	/// </para>
	/// </summary>
	public void Write(int textureId, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var texture = _textures[Slot(textureId)];
		TextureUpdates.Check(textureId, texture.Width, texture.Height, texture.BytesPerTexel, (int)texture.MipLevels, (int)texture.Layers, region, texels.Length);

		TransitionImage(_uploads.Recorder(), texture.Image, WholeOf(texture),
			ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferDstOptimal,
			PipelineStageFlags2.AllCommandsBit, AccessFlags2.None,
			PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
		CopyRows(texture.Image, mip: 0, layer: 0, region, texels);
		Close(texture);
	}

	/// <summary>
	/// Release a texture: its id stops resolving at once, and its image waits until frame
	/// <paramref name="lastReadingFrame"/> has completed — a frame already submitted may still sample it, and the upload
	/// batch that fills it rides ahead of the next frame, so the caller names that next frame. Returns the view, which
	/// lives until then, so the caller can evict whatever is keyed by its handle before the driver can reuse it.
	/// </summary>
	public ImageView Release(int textureId, ulong lastReadingFrame)
	{
		var slot = Slot(textureId);
		var texture = _textures[slot];
		_releasing.Add((texture, lastReadingFrame));
		_textures[slot] = new StoredTexture { Released = true };
		return texture.View;
	}

	/// <summary>Destroy the image of every released texture whose last reading frame is <paramref name="completedFrame"/> or earlier.</summary>
	public void CollectReleased(ulong completedFrame)
	{
		for (var i = _releasing.Count - 1; i >= 0; i--)
		{
			if (_releasing[i].LastReadingFrame > completedFrame)
				continue;
			Destroy(_releasing[i].Texture);
			_releasing.RemoveAt(i);
		}
	}

	private void Destroy(in StoredTexture texture)
	{
		if (texture.View.Handle != 0)
			_vk.DestroyImageView(_ctx.Device, texture.View, null);
		if (texture.Image.Handle != 0)
			_vk.DestroyImage(_ctx.Device, texture.Image, null);
		texture.Allocation.Dispose();
	}

	// A device-local sampled image, with nothing in it yet and in no layout.
	private StoredTexture MakeImage(int width, int height, TextureFormat textureFormat, uint mipLevels, uint layers)
	{
		// Ids are never reused, and from DebugTextureBase up they name graph resources instead; refuse before allocating.
		if (_textures.Count + 1 >= InspectableResource.DebugTextureBase)
		{
			throw new VulkanException(
				$"This engine has minted {_textures.Count} texture ids, the most it can: ids are never reused, so that a released " +
				$"texture's stale handle fails rather than naming its successor, and ids from {InspectableResource.DebugTextureBase} " +
				"up name graph resources for the resource viewer.");
		}

		var format = textureFormat switch
		{
			TextureFormat.Rgba8Srgb => VkFormat.R8G8B8A8Srgb,
			TextureFormat.Rgba8Unorm => VkFormat.R8G8B8A8Unorm,
			TextureFormat.Rgba16F => VkFormat.R16G16B16A16Sfloat,
			_ => throw new VulkanException($"No Vulkan texture format mapping for {textureFormat}."),
		};
		var isCube = layers == 6;
		ImageCreateInfo imageInfo = new()
		{
			SType = StructureType.ImageCreateInfo,
			Flags = isCube ? ImageCreateFlags.CreateCubeCompatibleBit : ImageCreateFlags.None,
			ImageType = ImageType.Type2D,
			Format = format,
			Extent = new Extent3D((uint)width, (uint)height, 1),
			MipLevels = mipLevels,
			ArrayLayers = layers,
			Samples = SampleCountFlags.Count1Bit,
			Tiling = ImageTiling.Optimal,
			Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
			SharingMode = SharingMode.Exclusive,
			InitialLayout = ImageLayout.Undefined,
		};
		_vk.CreateImage(_ctx.Device, in imageInfo, null, out var image).Check("vkCreateImage");
		_vk.GetImageMemoryRequirements(_ctx.Device, image, out var req);
		MemoryRequirements reqs = new() { Size = req.Size, Alignment = req.Alignment, MemoryTypeBits = req.MemoryTypeBits };
		var allocation = _allocator.AllocateMemory(in reqs, new AllocationCreateInfo { Usage = MemoryUsage.GPU_Only });
		allocation.BindImageMemory(image).Check("vmaBindImageMemory");

		ImageViewCreateInfo viewInfo = new()
		{
			SType = StructureType.ImageViewCreateInfo,
			Image = image,
			ViewType = isCube ? ImageViewType.TypeCube : ImageViewType.Type2D,
			Format = format,
			SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mipLevels, 0, layers),
		};
		_vk.CreateImageView(_ctx.Device, in viewInfo, null, out var view).Check("vkCreateImageView");

		return new StoredTexture
		{
			Image = image,
			Allocation = allocation,
			View = view,
			Width = width,
			Height = height,
			BytesPerTexel = textureFormat.BytesPerTexel,
			MipLevels = mipLevels,
			Layers = layers,
		};
	}

	private Texture Keep(in StoredTexture texture)
	{
		_textures.Add(texture);
		return new Texture(_textures.Count, texture.Width, texture.Height);
	}

	private static ImageSubresourceRange WholeOf(in StoredTexture texture) => new(ImageAspectFlags.ColorBit, 0, texture.MipLevels, 0, texture.Layers);

	// Make a new image ready to copy into.
	private void OpenNew(in StoredTexture texture) =>
		TransitionImage(_uploads.Recorder(), texture.Image, WholeOf(texture),
			ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
			PipelineStageFlags2.TopOfPipeBit, AccessFlags2.None,
			PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);

	// Make an image that was copied into ready to sample, for every draw after this.
	private void Close(in StoredTexture texture) =>
		TransitionImage(_uploads.Recorder(), texture.Image, WholeOf(texture),
			ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
			PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit,
			PipelineStageFlags2.AllCommandsBit, AccessFlags2.ShaderSampledReadBit);

	// Copy tightly packed texels into part of one level of an image that is open to copies, as many rows at a time as are
	// staged in one piece. The pieces don't overlap, so nothing has to order them.
	private void CopyRows(Image image, uint mip, uint layer, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var rowBytes = texels.Length / region.Height;
		var most = StagingBlocks<VulkanStagingBlock>.BlockBytes / rowBytes;
		for (var row = 0; row < region.Height; row += most)
		{
			var rows = Math.Min(most, region.Height - row);
			var (staging, offset) = _uploads.Stage(texels.Slice(row * rowBytes, rows * rowBytes));
			BufferImageCopy copy = new()
			{
				BufferOffset = offset,
				ImageSubresource = new ImageSubresourceLayers { AspectMask = ImageAspectFlags.ColorBit, MipLevel = mip, BaseArrayLayer = layer, LayerCount = 1 },
				ImageOffset = new Offset3D(region.X, region.Y + row, 0),
				ImageExtent = new Extent3D((uint)region.Width, (uint)rows, 1),
			};
			_vk.CmdCopyBufferToImage(_uploads.Recorder(), staging, image, ImageLayout.TransferDstOptimal, 1, in copy);
		}
	}

	private void TransitionImage(
		CommandBuffer cmd, Image image, ImageSubresourceRange range,
		ImageLayout oldLayout, ImageLayout newLayout,
		PipelineStageFlags2 srcStage, AccessFlags2 srcAccess,
		PipelineStageFlags2 dstStage, AccessFlags2 dstAccess)
	{
		ImageMemoryBarrier2 barrier = new()
		{
			SType = StructureType.ImageMemoryBarrier2,
			SrcStageMask = srcStage,
			SrcAccessMask = srcAccess,
			DstStageMask = dstStage,
			DstAccessMask = dstAccess,
			OldLayout = oldLayout,
			NewLayout = newLayout,
			SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
			DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
			Image = image,
			SubresourceRange = range,
		};
		DependencyInfo dependency = new()
		{
			SType = StructureType.DependencyInfo,
			ImageMemoryBarrierCount = 1,
			PImageMemoryBarriers = &barrier,
		};
		_vk.CmdPipelineBarrier2(cmd, in dependency);
	}

	public void Dispose()
	{
		foreach (var texture in _textures)
		{
			if (!texture.Released)
				Destroy(texture);
		}
		_textures.Clear();
		foreach (var (texture, _) in _releasing)
			Destroy(texture);
		_releasing.Clear();
	}
}
