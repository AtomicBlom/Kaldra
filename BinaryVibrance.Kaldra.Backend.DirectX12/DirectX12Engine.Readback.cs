using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Graph;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;
using Silk.NET.DXGI;
using DxgiFormat = Silk.NET.DXGI.Format;
using Format = BinaryVibrance.Kaldra.Core.Graph.Format;

namespace BinaryVibrance.Kaldra.Backend.DirectX12;

public sealed unsafe partial class DirectX12Engine
{
	// How the present target copies out for a capture: the 8-bit SDR formats, or the half-float scRGB of an HDR target.
	// Anything else (a 10-bit packed format) is not one CaptureWriter can read, and is refused rather than misread.
	private CaptureLayout? CaptureLayoutOf() => _presentTarget.Format switch
	{
		DxgiFormat.FormatR8G8B8A8Unorm or DxgiFormat.FormatR8G8B8A8UnormSrgb => CaptureLayout.Rgba8,
		DxgiFormat.FormatB8G8R8A8Unorm or DxgiFormat.FormatB8G8R8A8UnormSrgb => CaptureLayout.Bgra8,
		DxgiFormat.FormatR16G16B16A16Float => CaptureLayout.Rgba16Float,
		_ => null,
	};

	/// <summary>Record the copy of <paramref name="backbuffer"/> (already in COPY_SOURCE) into the readback buffer; returns the row pitch.</summary>
	private uint CopyBackbufferToReadback(ComPtr<ID3D12Resource> backbuffer)
	{
		var width = _presentTarget.Width;
		var height = _presentTarget.Height;
		var rowPitch = Align(width * (uint)CaptureWriter.BytesPerPixel(CaptureLayoutOf() ?? CaptureLayout.Rgba8), 256); // D3D12_TEXTURE_DATA_PITCH_ALIGNMENT
		EnsureReadback((ulong)rowPitch * height);

		var dst = new TextureCopyLocation
		{
			PResource = _readback.Handle,
			Type = TextureCopyType.PlacedFootprint,
			Anonymous = new TextureCopyLocationUnion
			{
				PlacedFootprint = new PlacedSubresourceFootprint
				{
					Offset = 0,
					Footprint = new SubresourceFootprint { Format = _presentTarget.Format, Width = width, Height = height, Depth = 1, RowPitch = rowPitch }
				}
			}
		};
		var src = new TextureCopyLocation
		{
			PResource = backbuffer.Handle,
			Type = TextureCopyType.SubresourceIndex,
			Anonymous = new TextureCopyLocationUnion { SubresourceIndex = 0 }
		};
		_commandList.CopyTextureRegion(&dst, 0, 0, 0, &src, (Box*)null);
		return rowPitch;
	}

	private void EnsureReadback(ulong size)
	{
		if (_readback.Handle is not null && _readbackSize >= size)
			return;
		if (_readback.Handle is not null)
			_readback.Dispose();

		var heapProps = new HeapProperties
		{
			Type = HeapType.Readback,
			CPUPageProperty = CpuPageProperty.Unknown,
			MemoryPoolPreference = MemoryPool.Unknown,
			CreationNodeMask = 1,
			VisibleNodeMask = 1
		};
		var desc = new ResourceDesc
		{
			Dimension = ResourceDimension.Buffer,
			Alignment = 0,
			Width = size,
			Height = 1,
			DepthOrArraySize = 1,
			MipLevels = 1,
			Format = Silk.NET.DXGI.Format.FormatUnknown,
			SampleDesc = new SampleDesc { Count = 1, Quality = 0 },
			Layout = TextureLayout.LayoutRowMajor,
			Flags = ResourceFlags.None
		};
		SilkMarshal.ThrowHResult(_ctx.Device.CreateCommittedResource(
			&heapProps, HeapFlags.None, &desc, ResourceStates.CopyDest, (ClearValue*)null, out ComPtr<ID3D12Resource> madeReadback));
		_readback = madeReadback;
		_readbackSize = size;
	}

	private void WriteCapture(string path, uint rowPitch)
	{
		var width = (int)_presentTarget.Width;
		var height = (int)_presentTarget.Height;
		// TakeCapturePath only lets a capture through for a format with a layout.
		var layout = CaptureLayoutOf()!.Value;

		void* mapped;
		SilkMarshal.ThrowHResult(_readback.Map(0, (Silk.NET.Direct3D12.Range*)null, &mapped));
		try
		{
			var pixels = new ReadOnlySpan<byte>(mapped, checked((int)(rowPitch * (uint)height)));
			CaptureWriter.Write(path, layout, width, height, pixels, (int)rowPitch);
		}
		finally
		{
			_readback.Unmap(0, (Silk.NET.Direct3D12.Range*)null);
		}
		KaldraLog.Info($"DirectX12 captured {width}x{height} -> {path}");
	}

	// Record the copy of each readback target into the slot's READBACK buffer (after the passes that wrote + read it).
	// The pre-copy transitions come from the derived plan; EmitGraphTransition tracks the real D3D12 state, so next
	// frame's first use of the target transitions from the right one. No-op when the graph has no readback target.
	private void RecordReadback(uint index)
	{
		EmitGraphTransitions(index, Barriers.ReadbackTransitions.AsSpan());

		var transients = _transients!; // non-null throughout recording (SetGraph built it)
		foreach (var readback in _readbacks)
		{
			var dst = new TextureCopyLocation
			{
				PResource = readback.Readback[index].Handle,
				Type = TextureCopyType.PlacedFootprint,
				Anonymous = new TextureCopyLocationUnion
				{
					PlacedFootprint = new PlacedSubresourceFootprint
					{
						Offset = 0,
						Footprint = new SubresourceFootprint { Format = transients.Format(index, readback.Id), Width = readback.Width, Height = readback.Height, Depth = 1, RowPitch = readback.RowPitch }
					}
				}
			};
			var src = new TextureCopyLocation
			{
				PResource = transients.Resource(index, readback.Id).Handle,
				Type = TextureCopyType.SubresourceIndex,
				Anonymous = new TextureCopyLocationUnion { SubresourceIndex = 0 }
			};
			_commandList.CopyTextureRegion(&dst, 0, 0, 0, &src, (Box*)null);
			readback.Valid[index] = true;
		}
	}

	// Repack the slot's readback buffers tight (this frame's wait guaranteed their copies finished) and hand them to
	// StoreReadback — D3D12 pads each row to 256 bytes, so copy row by row into the packed scratch. The app decodes
	// whatever format it declared. No-op until a slot's first copy.
	private void DownloadReadback(uint index)
	{
		foreach (var readback in _readbacks)
		{
			if (!readback.Valid[index])
				continue;
			var stride = readback.Width * readback.BytesPerTexel; // packed (unpadded) row stride
			void* mapped;
			SilkMarshal.ThrowHResult(readback.Readback[index].Map(0, (Silk.NET.Direct3D12.Range*)null, &mapped));
			var src = (byte*)mapped;
			for (uint y = 0; y < readback.Height; y++)
			{
				var row = new ReadOnlySpan<byte>(src + (long)y * readback.RowPitch, (int)stride);
				row.CopyTo(new Span<byte>(readback.Packed, (int)(y * stride), (int)stride));
			}
			readback.Readback[index].Unmap(0, (Silk.NET.Direct3D12.Range*)null);
			StoreReadback(readback.Id, readback.Packed);
		}
	}

	// Read this slot's resolved timestamps and decode them into _timings + the frame total. Called after the slot's
	// fence, so the resolve is complete. The readback buffer is tightly-packed UINT64 (no row pitch); the timestamp
	// frequency is ticks per second, so 1000/frequency is the milliseconds-per-tick the decoder needs.
	private void DownloadTiming(uint index)
	{
		if (!GpuTimingEnabled || _timingHeap.Handle is null || _timingPassCount == 0 || !_timingValid[index])
			return;

		void* mapped;
		SilkMarshal.ThrowHResult(_timingReadback[index].Map(0, (Silk.NET.Direct3D12.Range*)null, &mapped));
		var t = new ReadOnlySpan<ulong>(mapped, 2 * _timingPassCount);
		DecodeTimings(t, Barriers, 1000.0 / _timestampFrequency);
		_timingReadback[index].Unmap(0, (Silk.NET.Direct3D12.Range*)null);
	}

	private ComPtr<ID3D12Resource> CreateReadbackBuffer(ulong size)
	{
		var heapProps = new HeapProperties { Type = HeapType.Readback, CPUPageProperty = CpuPageProperty.Unknown, MemoryPoolPreference = MemoryPool.Unknown, CreationNodeMask = 1, VisibleNodeMask = 1 };
		var desc = new ResourceDesc
		{
			Dimension = ResourceDimension.Buffer,
			Alignment = 0,
			Width = size,
			Height = 1,
			DepthOrArraySize = 1,
			MipLevels = 1,
			Format = DxgiFormat.FormatUnknown,
			SampleDesc = new SampleDesc { Count = 1, Quality = 0 },
			Layout = TextureLayout.LayoutRowMajor,
			Flags = ResourceFlags.None
		};
		ComPtr<ID3D12Resource> buffer = default;
		SilkMarshal.ThrowHResult(_ctx.Device.CreateCommittedResource(
			&heapProps, HeapFlags.None, &desc, ResourceStates.CopyDest, (ClearValue*)null, out buffer));
		return buffer;
	}


	private static uint Align(uint value, uint alignment) => (value + alignment - 1) & ~(alignment - 1);
}
