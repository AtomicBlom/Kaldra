using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;
using DxgiFormat = Silk.NET.DXGI.Format;

namespace BinaryVibrance.Kaldra.Backend.DirectX12;

/// <summary>
/// Owns GPU-resident textures — the DirectX12 counterpart of the Vulkan backend's <c>VulkanTextureStore</c>.
/// Each texture is a DEFAULT-heap committed <c>Texture2D</c> (or <c>Texture3D</c>, for a volume) with a full mip chain,
/// uploaded once from an UPLOAD-heap staging buffer via per-subresource <c>CopyTextureRegion</c>, then left where
/// any shader stage may sample it. Mip levels arrive pre-built on the CPU in <see cref="TextureData"/>, so the
/// store just lays each level into the staging buffer at the footprint <c>GetCopyableFootprints</c> reports.
/// The copies are recorded into the shared <see cref="DirectX12UploadBatch"/>, which executes them ahead of the
/// frame that samples them rather than blocking on each one. A texture lives until teardown or, when the app releases
/// it, until the frame fence passes the last frame that can read it.
/// </summary>
internal sealed unsafe class DirectX12TextureStore : IDisposable
{
	private struct StoredTexture
	{
		public ComPtr<ID3D12Resource> Resource;
		public DxgiFormat Format;
		public bool Released; // the id's slot after IEngine.ReleaseTexture: no resource, and Slot refuses it

		// What it was created as, which its SRVs follow and an update is held to
		public TextureDescriptor Descriptor;
	}

	// Where every texture rests between uploads: readable by any stage, since a dispatch may sample one as a draw does.
	private const ResourceStates Sampled = ResourceStates.PixelShaderResource | ResourceStates.NonPixelShaderResource;

	private readonly DirectX12Context _ctx;
	private readonly List<StoredTexture> _textures = [];
	// Released textures whose resources a frame in flight (or a pending upload) may still read, each with the frame-fence
	// value signalled after the last work that can.
	private readonly List<(StoredTexture Texture, ulong LastReadingFence)> _releasing = [];

	private readonly DirectX12UploadBatch _uploads;

	public DirectX12TextureStore(DirectX12Context ctx, DirectX12UploadBatch uploads)
	{
		_ctx = ctx;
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
			throw new InvalidOperationException(
				$"DirectX12: texture id {textureId} was not created by this engine ({(textureId == 0 ? "0 is default(Texture), an unassigned handle" : $"only ids 1..{_textures.Count} exist")}). " +
				"Textures come from IEngine.CreateTexture / CreateTextureAsync.");
		}
		if (_textures[textureId - 1].Released)
			throw new InvalidOperationException($"DirectX12: texture id {textureId} was released by IEngine.ReleaseTexture; its handle can no longer be sampled or released.");
		return textureId - 1;
	}

	/// <summary>Upload a texture + its mip chain and return a handle a material can bundle.</summary>
	public Texture Create(TextureData data)
	{
		// Created ready to receive the copies, which are recorded into the shared upload batch rather than a list of their
		// own. The batch executes before the frame that samples the texture, so nothing has to wait here.
		var texture = MakeResource(data.Descriptor, ResourceStates.CopyDest);
		for (var i = 0; i < data.Levels.Count; i++)
		{
			var (level, region) = TextureUpdates.PlaceOf(data.Descriptor, i);
			CopyImages(texture, level, region, data.Levels[i].Pixels);
		}
		Transition(_uploads.Recorder(), texture.Resource, ResourceStates.CopyDest, Sampled);
		return Keep(texture);
	}

	/// <summary>Make a texture with nothing in it, and return its handle. D3D12 zeroes new committed memory "almost always",
	/// which isn't a promise, so every level of it is cleared: only a render target or an unordered-access texture has a clear
	/// of its own, so zeros are staged once and copied over all of it.</summary>
	public Texture CreateBlank(in TextureDescriptor descriptor)
	{
		var texture = MakeResource(descriptor, ResourceStates.CopyDest);
		// The largest level's rows are the longest, so what clears it clears the rest
		var texelBytes = descriptor.Format.BytesPerTexel;
		var most = Math.Min(descriptor.Height, StagingBlocks<DirectX12StagingBlock>.BlockBytes / PitchOf(descriptor.Width * texelBytes));
		_uploads.Stage(most * PitchOf(descriptor.Width * texelBytes), out var nothing, out var offset).Clear();
		// No more is staged until every copy out of it is recorded, so all of them are in the batch that holds it.
		for (var level = 0; level < descriptor.MipLevels; level++)
		{
			var (width, height, depth) = descriptor.SizeAt(level);
			// A volume has one layer and the rest one slice, so this is every image of the level
			for (var z = 0; z < depth * descriptor.Layers; z++)
				for (var row = 0; row < height; row += most)
					CopyPiece(texture, level, new TextureRegion(0, row, width, Math.Min(most, height - row), z), nothing, offset, PitchOf(width * texelBytes));
		}
		Transition(_uploads.Recorder(), texture.Resource, ResourceStates.CopyDest, Sampled);
		return Keep(texture);
	}

	// A DEFAULT-heap committed texture with the full mip chain. An array's layers and a cube's faces are array slices, and
	// only the SRV tells them apart; a volume is a resource of its own kind.
	private StoredTexture MakeResource(in TextureDescriptor descriptor, ResourceStates state)
	{
		// Ids are never reused, and from DebugTextureBase up they name graph resources instead; refuse before allocating.
		if (_textures.Count + 1 >= InspectableResource.DebugTextureBase)
		{
			throw new InvalidOperationException(
				$"DirectX12: this engine has minted {_textures.Count} texture ids, the most it can: ids are never reused, so that a " +
				$"released texture's stale handle fails rather than naming its successor, and ids from {InspectableResource.DebugTextureBase} " +
				"up name graph resources for the resource viewer.");
		}

		var format = descriptor.Format switch
		{
			TextureFormat.Rgba8Srgb => DxgiFormat.FormatR8G8B8A8UnormSrgb,
			TextureFormat.Rgba8Unorm => DxgiFormat.FormatR8G8B8A8Unorm,
			TextureFormat.Rgba16F => DxgiFormat.FormatR16G16B16A16Float,
			_ => throw new NotSupportedException($"No DirectX12 texture format mapping for {descriptor.Format}."),
		};
		var defaultHeap = new HeapProperties { Type = HeapType.Default, CPUPageProperty = CpuPageProperty.Unknown, MemoryPoolPreference = MemoryPool.Unknown, CreationNodeMask = 1, VisibleNodeMask = 1 };
		var desc = new ResourceDesc
		{
			Dimension = descriptor.Shape == TextureShape.Volume ? ResourceDimension.Texture3D : ResourceDimension.Texture2D,
			Alignment = 0,
			Width = (ulong)descriptor.Width,
			Height = (uint)descriptor.Height,
			DepthOrArraySize = (ushort)(descriptor.Shape == TextureShape.Volume ? descriptor.Depth : descriptor.Layers),
			MipLevels = (ushort)descriptor.MipLevels,
			Format = format,
			SampleDesc = new Silk.NET.DXGI.SampleDesc { Count = 1, Quality = 0 },
			Layout = TextureLayout.LayoutUnknown,
			Flags = ResourceFlags.None,
		};
		ComPtr<ID3D12Resource> resource = default;
		SilkMarshal.ThrowHResult(_ctx.Device.CreateCommittedResource(
			&defaultHeap, HeapFlags.None, &desc, state, (ClearValue*)null, out resource));

		return new StoredTexture
		{
			Resource = resource,
			Format = format,
			Descriptor = descriptor,
		};
	}

	private Texture Keep(in StoredTexture texture)
	{
		_textures.Add(texture);
		return new Texture(_textures.Count, texture.Descriptor);
	}

	// D3D12 numbers a texture's subresources layer by layer, each layer's levels together. A volume's slices are all in one.
	private static uint SubresourceOf(in TextureDescriptor texture, int level, int layer) =>
		(uint)(texture.Shape == TextureShape.Volume ? level : layer * texture.MipLevels + level);

	// Copy tightly packed texels into part of one level of a texture that is open to copies, a layer or a slice at a time.
	private void CopyImages(in StoredTexture texture, int level, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var imageBytes = texels.Length / region.Depth;
		for (var i = 0; i < region.Depth; i++)
			CopyRows(texture, level, region with { Z = region.Z + i, Depth = 1 }, texels.Slice(i * imageBytes, imageBytes));
	}

	// Copy one image, as many rows at a time as are staged in one piece, each padded to the row pitch D3D12 copies by.
	private void CopyRows(in StoredTexture texture, int level, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var rowBytes = texels.Length / region.Height;
		var pitch = PitchOf(rowBytes);
		var most = StagingBlocks<DirectX12StagingBlock>.BlockBytes / pitch;
		for (var row = 0; row < region.Height; row += most)
		{
			var rows = Math.Min(most, region.Height - row);
			var staged = _uploads.Stage(rows * pitch, out var buffer, out var offset);
			for (var i = 0; i < rows; i++)
				texels.Slice((row + i) * rowBytes, rowBytes).CopyTo(staged[(i * pitch)..]);
			CopyPiece(texture, level, region with { Y = region.Y + row, Height = rows }, buffer, offset, pitch);
		}
	}

	// Record the copy of one staged piece into the part of one image it fills. A volume's slices are depths in one subresource.
	private void CopyPiece(in StoredTexture texture, int level, in TextureRegion part, ComPtr<ID3D12Resource> staging, ulong offset, int pitch)
	{
		var to = new TextureCopyLocation
		{
			PResource = texture.Resource.Handle,
			Type = TextureCopyType.SubresourceIndex,
			Anonymous = new TextureCopyLocationUnion { SubresourceIndex = SubresourceOf(texture.Descriptor, level, part.Z) },
		};
		var from = new TextureCopyLocation
		{
			PResource = staging.Handle,
			Type = TextureCopyType.PlacedFootprint,
			Anonymous = new TextureCopyLocationUnion
			{
				PlacedFootprint = new PlacedSubresourceFootprint
				{
					Offset = offset,
					Footprint = new SubresourceFootprint { Format = texture.Format, Width = (uint)part.Width, Height = (uint)part.Height, Depth = 1, RowPitch = (uint)pitch },
				},
			},
		};
		var slice = texture.Descriptor.Shape == TextureShape.Volume ? (uint)part.Z : 0;
		_uploads.Recorder().CopyTextureRegion(&to, (uint)part.X, (uint)part.Y, slice, &from, (Box*)null);
	}

	// A row of that many bytes, padded to what D3D12 copies by (D3D12_TEXTURE_DATA_PITCH_ALIGNMENT).
	private static int PitchOf(int rowBytes) => (rowBytes + 255) & ~255;

	/// <summary>The texture resource a material binding creates an SRV over.</summary>
	public ComPtr<ID3D12Resource> Resource(int textureId) => _textures[Slot(textureId)].Resource;

	/// <summary>The DXGI format an SRV over this texture uses.</summary>
	public DxgiFormat SrvFormat(int textureId) => _textures[Slot(textureId)].Format;

	/// <summary>What a live texture was created as: its shape decides the SRV's dimension, and its mip count what the SRV exposes.</summary>
	public TextureDescriptor DescriptorOf(int textureId) => _textures[Slot(textureId)].Descriptor;

	/// <summary>
	/// Copy <paramref name="texels"/> into part of one level of a texture's resource in place, through the upload batch, ahead
	/// of the next frame. The resource is not replaced, so the SRVs naming it stay. Only the subresources written change
	/// state, so filling a large array a layer at a time costs each time what that layer does.
	/// <para>
	/// Frames already executed may still sample the texture, and an update before this one may still be writing it. Queue
	/// order answers both rather than a wait: the copy is bracketed by transitions out of and back into
	/// the shader-resource states, and a transition waits for the queue's earlier work on the resource.
	/// </para>
	/// </summary>
	public void Write(int textureId, int level, in TextureRegion region, ReadOnlySpan<byte> texels)
	{
		var texture = _textures[Slot(textureId)];
		TransitionWritten(texture, level, region, Sampled, ResourceStates.CopyDest);
		CopyImages(texture, level, region, texels);
		TransitionWritten(texture, level, region, ResourceStates.CopyDest, Sampled);
	}

	// A barrier names one subresource or all of them, so several layers of one level are a barrier each
	private void TransitionWritten(in StoredTexture texture, int level, in TextureRegion region, ResourceStates before, ResourceStates after)
	{
		var images = texture.Descriptor.Shape == TextureShape.Volume ? 1 : region.Depth;
		for (var i = 0; i < images; i++)
			Transition(_uploads.Recorder(), texture.Resource, before, after, SubresourceOf(texture.Descriptor, level, region.Z + i));
	}

	private const uint AllSubresources = 0xffffffff;

	private static void Transition(ComPtr<ID3D12GraphicsCommandList> cmd, ComPtr<ID3D12Resource> resource, ResourceStates before, ResourceStates after, uint subresource = AllSubresources)
	{
		var barrier = new ResourceBarrier
		{
			Type = ResourceBarrierType.Transition,
			Flags = ResourceBarrierFlags.None,
			Anonymous = new ResourceBarrierUnion
			{
				Transition = new ResourceTransitionBarrier
				{
					PResource = resource.Handle,
					Subresource = subresource,
					StateBefore = before,
					StateAfter = after,
				},
			},
		};
		cmd.ResourceBarrier(1, &barrier);
	}

	/// <summary>
	/// Release a texture: its id stops resolving at once, and its resource waits until the frame fence reaches
	/// <paramref name="lastReadingFence"/>, the value signalled after the last frame — and the last upload batch — that
	/// may still read it.
	/// </summary>
	public void Release(int textureId, ulong lastReadingFence)
	{
		var slot = Slot(textureId);
		_releasing.Add((_textures[slot], lastReadingFence));
		_textures[slot] = new StoredTexture { Released = true };
	}

	/// <summary>Free the resource of every released texture whose last reading fence the frame fence has passed (<paramref name="completedFence"/>).</summary>
	public void CollectReleased(ulong completedFence)
	{
		for (var i = _releasing.Count - 1; i >= 0; i--)
		{
			if (_releasing[i].LastReadingFence > completedFence)
				continue;
			Destroy(_releasing[i].Texture);
			_releasing.RemoveAt(i);
		}
	}

	private static void Destroy(StoredTexture texture)
	{
		if (texture.Resource.Handle is not null)
			texture.Resource.Dispose();
	}

	public void Dispose()
	{
		foreach (var texture in _textures)
			Destroy(texture);
		_textures.Clear();
		foreach (var (texture, _) in _releasing)
			Destroy(texture);
		_releasing.Clear();
	}
}
