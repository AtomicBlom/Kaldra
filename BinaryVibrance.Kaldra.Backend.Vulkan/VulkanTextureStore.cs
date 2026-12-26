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

		// What it was created as, which an update is held to
		public TextureDescriptor Descriptor;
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
		var texture = MakeImage(data.Descriptor);

		// Recorded into the shared upload batch rather than a command buffer of its own: the transition to
		// ShaderReadOnly at the end is what orders these copies before any later-submitted draw that samples the
		// texture, so nothing has to wait here.
		OpenNew(texture);
		for (var i = 0; i < data.Levels.Count; i++)
		{
			var (level, region) = TextureUpdates.PlaceOf(data.Descriptor, i);
			CopyImages(texture, level, region, data.Levels[i].Pixels);
		}
		Close(texture, WholeOf(texture));
		return Keep(texture);
	}

	/// <summary>Make a texture with nothing in it, and return its handle. Vulkan leaves an image's first contents undefined, so
	/// every level of it is cleared.</summary>
	public Texture CreateBlank(in TextureDescriptor descriptor)
	{
		var texture = MakeImage(descriptor);
		var range = WholeOf(texture);
		ClearColorValue nothing = default;
		OpenNew(texture);
		_vk.CmdClearColorImage(_uploads.Recorder(), texture.Image, ImageLayout.TransferDstOptimal, in nothing, 1, in range);
		Close(texture, range);
		return Keep(texture);
	}

	/// <summary>The sampled image view a material binding points at.</summary>
	public ImageView View(int textureId) => _textures[Slot(textureId)].View;

	/// <summary>What a live texture was created as.</summary>
	public TextureDescriptor DescriptorOf(int textureId) => _textures[Slot(textureId)].Descriptor;

	/// <summary>
	/// Copy <paramref name="texels"/> into part of one level of a texture's image in place, through the upload batch, ahead of
	/// the next frame. The image is not replaced, so its view, and every set naming it, stays. Only the level and the layers
	/// written change layout, so filling a large array a layer at a time costs each time what that layer does.
	/// <para>
	/// Frames already submitted may still sample the image, and an update before this one may still be writing it. Queue
	/// order answers both rather than a wait: the copy starts with a barrier whose first scope is every earlier command on
	/// the queue, so the GPU finishes those first.
	/// </para>
	/// </summary>
	public void Write(int textureId, int level, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var texture = _textures[Slot(textureId)];
		// A volume's slices are one subresource, however many of them are written
		var isVolume = texture.Descriptor.Shape == TextureShape.Volume;
		ImageSubresourceRange written = new(ImageAspectFlags.ColorBit, (uint)level, 1, isVolume ? 0 : (uint)region.Z, isVolume ? 1 : (uint)region.Depth);

		TransitionImage(_uploads.Recorder(), texture.Image, written,
			ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferDstOptimal,
			PipelineStageFlags2.AllCommandsBit, AccessFlags2.None,
			PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
		CopyImages(texture, level, region, texels);
		Close(texture, written);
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
	private StoredTexture MakeImage(in TextureDescriptor descriptor)
	{
		// Ids are never reused, and from DebugTextureBase up they name graph resources instead; refuse before allocating.
		if (_textures.Count + 1 >= InspectableResource.DebugTextureBase)
		{
			throw new VulkanException(
				$"This engine has minted {_textures.Count} texture ids, the most it can: ids are never reused, so that a released " +
				$"texture's stale handle fails rather than naming its successor, and ids from {InspectableResource.DebugTextureBase} " +
				"up name graph resources for the resource viewer.");
		}

		var format = descriptor.Format switch
		{
			TextureFormat.Rgba8Srgb => VkFormat.R8G8B8A8Srgb,
			TextureFormat.Rgba8Unorm => VkFormat.R8G8B8A8Unorm,
			TextureFormat.Rgba16F => VkFormat.R16G16B16A16Sfloat,
			_ => throw new VulkanException($"No Vulkan texture format mapping for {descriptor.Format}."),
		};
		var viewType = descriptor.Shape switch
		{
			TextureShape.Flat => ImageViewType.Type2D,
			TextureShape.Array => ImageViewType.Type2DArray,
			TextureShape.Cube => ImageViewType.TypeCube,
			TextureShape.Volume => ImageViewType.Type3D,
			_ => throw new VulkanException($"No Vulkan image view for a {descriptor.Shape} texture."),
		};
		var (mipLevels, layers) = ((uint)descriptor.MipLevels, (uint)descriptor.Layers);
		ImageCreateInfo imageInfo = new()
		{
			SType = StructureType.ImageCreateInfo,
			Flags = descriptor.Shape == TextureShape.Cube ? ImageCreateFlags.CreateCubeCompatibleBit : ImageCreateFlags.None,
			ImageType = descriptor.Shape == TextureShape.Volume ? ImageType.Type3D : ImageType.Type2D,
			Format = format,
			Extent = new Extent3D((uint)descriptor.Width, (uint)descriptor.Height, (uint)descriptor.Depth),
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
			ViewType = viewType,
			Format = format,
			SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mipLevels, 0, layers),
		};
		_vk.CreateImageView(_ctx.Device, in viewInfo, null, out var view).Check("vkCreateImageView");

		return new StoredTexture
		{
			Image = image,
			Allocation = allocation,
			View = view,
			Descriptor = descriptor,
		};
	}

	private Texture Keep(in StoredTexture texture)
	{
		_textures.Add(texture);
		return new Texture(_textures.Count, texture.Descriptor);
	}

	private static ImageSubresourceRange WholeOf(in StoredTexture texture) =>
		new(ImageAspectFlags.ColorBit, 0, (uint)texture.Descriptor.MipLevels, 0, (uint)texture.Descriptor.Layers);

	// Make a new image ready to copy into.
	private void OpenNew(in StoredTexture texture) =>
		TransitionImage(_uploads.Recorder(), texture.Image, WholeOf(texture),
			ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
			PipelineStageFlags2.TopOfPipeBit, AccessFlags2.None,
			PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);

	// Make what was copied into of an image ready to sample, for every draw after this.
	private void Close(in StoredTexture texture, in ImageSubresourceRange written) =>
		TransitionImage(_uploads.Recorder(), texture.Image, written,
			ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
			PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit,
			PipelineStageFlags2.AllCommandsBit, AccessFlags2.ShaderSampledReadBit);

	// Copy tightly packed texels into part of one level of a texture that is open to copies, a layer or a slice at a time.
	private void CopyImages(in StoredTexture texture, int level, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var isVolume = texture.Descriptor.Shape == TextureShape.Volume;
		var imageBytes = texels.Length / region.Depth;
		for (var i = 0; i < region.Depth; i++)
		{
			var z = region.Z + i;
			CopyRows(texture.Image, (uint)level, isVolume ? 0 : (uint)z, isVolume ? z : 0, region, texels.Slice(i * imageBytes, imageBytes));
		}
	}

	// Copy one image, as many rows at a time as are staged in one piece. The pieces don't overlap, so nothing has to order
	// them.
	private void CopyRows(Image image, uint mip, uint layer, int slice, in TextureRegion region, ReadOnlySpan<byte> texels)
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
				ImageOffset = new Offset3D(region.X, region.Y + row, slice),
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
