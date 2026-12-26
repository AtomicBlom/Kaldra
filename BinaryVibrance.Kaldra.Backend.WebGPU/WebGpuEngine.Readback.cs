using System.Runtime.Versioning;

using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.WebGPU;

/// <summary>
/// Frame capture (and, later, graph readback) over WebGPU's asynchronous map. A capture copies the backbuffer into
/// a MAP_READ buffer within the frame's command stream, then — because <c>mapAsync</c> resolves on a later task —
/// starts the map after submit and polls it on subsequent frames. When it lands, the padded rows are de-padded (and
/// BGRA→RGBA swapped for the usual BGRA canvas) and PNG-encoded on the CPU, bypassing the flaky headless compositor.
/// </summary>
[SupportedOSPlatform("browser")]
internal sealed partial class WebGpuEngine
{
	private enum CaptureState { Idle, CopyRecorded, Mapping }

	private const int CaptureSlot = 0;

	private int _captureBuffer = -1;
	private int _captureBufferSize;
	private CaptureState _captureState;
	private CaptureRequest? _capture; // what the copy under way is for
	private int _captureWidth, _captureHeight, _captureBytesPerRow;

	// Record the backbuffer→buffer copy into this frame's command stream if a capture was requested and none is in
	// flight. Called after the passes are recorded, before the stream is finished.
	private void RecordCaptureIfRequested()
	{
		if (_captureState != CaptureState.Idle || Capture is null)
			return;

		_captureWidth = _width;
		_captureHeight = _height;
		_captureBytesPerRow = Align256(_width * 4);
		var size = _captureBytesPerRow * _height;
		if (_captureBuffer < 0 || size > _captureBufferSize)
		{
			if (_captureBuffer >= 0)
				_handles.Release(WebGpuHandleAllocator.Buffers, _captureBuffer);
			_captureBuffer = _handles.Allocate(WebGpuHandleAllocator.Buffers);
			_captureBufferSize = size;
			WebGpuInterop.CreateBuffer(_captureBuffer, size, WebGpuStateMapping.BufferMapRead | WebGpuStateMapping.BufferCopyDst, "capture");
		}

		_writer.CopyTextureToBuffer(WebGpuHandleAllocator.BackbufferView, _width, _height, _captureBuffer, 0, _captureBytesPerRow);
		_capture = Capture;
		_captureState = CaptureState.CopyRecorded;
		Capture = null;
	}

	// The copy recorded this frame never runs, so the capture is requested again for the next one.
	private void AbandonCapture()
	{
		if (_captureState != CaptureState.CopyRecorded)
			return;
		_captureState = CaptureState.Idle;
		Capture ??= _capture;
		_capture = null;
	}

	// Drive the async map after the frame is submitted: start it the frame the copy was recorded, then poll until it
	// lands and deliver the capture.
	private void ServiceCapture()
	{
		switch (_captureState)
		{
			case CaptureState.CopyRecorded:
				WebGpuInterop.BeginReadbackMap(CaptureSlot, _captureBuffer);
				_captureState = CaptureState.Mapping;
				break;

			case CaptureState.Mapping:
				var padded = new byte[_captureBufferSize];
				var landed = WebGpuInterop.TryFetchReadback(CaptureSlot, padded);
				if (!landed && !WebGpuInterop.ReadbackFailed(CaptureSlot))
					return;
				// Idle before it is delivered, so one that can't be written doesn't keep every later one waiting
				var request = _capture!;
				_capture = null;
				_captureState = CaptureState.Idle;
				if (landed)
					DeliverCapture(request, padded);
				else
					KaldraLog.Error("[webgpu] The browser refused to read the captured frame back, so nothing was captured.");
				break;
		}
	}

	private void DeliverCapture(CaptureRequest request, byte[] padded)
	{
		// The canvas is always an 8-bit SDR format; an .exr path writes it decoded to linear, like the desktop capture.
		var layout = _surface.BackbufferFormat == Format.Bgra8Srgb ? CaptureLayout.Bgra8 : CaptureLayout.Rgba8;
		if (request.Path is not { } name)
		{
			DeliverCapture(request, layout, _captureWidth, _captureHeight, padded, _captureBytesPerRow);
			return;
		}

		// A page has no files of its own to write to, so one is handed to the browser
		using var file = new MemoryStream();
		CaptureWriter.Write(file, CaptureWriter.IsExr(name), layout, _captureWidth, _captureHeight, padded, _captureBytesPerRow);
		var bytes = file.ToArray();
		if (_settings.CaptureViaPost)
			WebGpuInterop.PostCapture(name, bytes);
		else
			WebGpuInterop.DownloadCapture(name, bytes);
	}

	private static int Align256(int value) => (value + 255) & ~255;
}
