using System.Runtime.InteropServices;

using BinaryVibrance.Kaldra.Backend.Metal;
using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// HDR output into a <c>CAMetalLayer</c>. What the backbuffer is and how a capture reads it hold anywhere. On a Mac, an
/// engine presents into a layer of the test's own, which it sets up as it does a host's: asked for HDR, it takes the
/// layer into half floats in extended linear sRGB with extended dynamic range on, reports HDR output, and a frame's
/// capture keeps the values above 1; asked for SDR, it leaves the layer in sRGB bytes. Off a Mac those are SKIPPED.
/// </summary>
[NotInParallel] // brings a Metal device up and down, as the other GPU tests do
public class MetalLayerHdrTests
{
	private const int Width = 64;
	private const int Height = 16;
	private static readonly float[] Ramp = [2f, 2f, 2f, 1f]; // probe scales this by uv.x: 0 at the left, 2 at the right

	[Test]
	public void An_hdr_backbuffer_is_half_floats_and_an_sdr_one_srgb_bytes()
	{
		MetalFormatMapping.Backbuffer(hdr: true).ShouldBe(Mtl.PixelFormat.Rgba16Float);
		MetalFormatMapping.Backbuffer(hdr: false).ShouldBe(Mtl.PixelFormat.Bgra8UnormSrgb);
	}

	[Test]
	public void A_capture_reads_each_backbuffer_in_its_own_layout()
	{
		MetalFormatMapping.CaptureLayoutOf(MetalFormatMapping.Backbuffer(hdr: true)).ShouldBe(CaptureLayout.Rgba16Float);
		MetalFormatMapping.CaptureLayoutOf(MetalFormatMapping.Backbuffer(hdr: false)).ShouldBe(CaptureLayout.Bgra8);
	}

	[Test]
	public void A_capture_of_a_format_no_backbuffer_has_throws() =>
		Should.Throw<MetalException>(() => MetalFormatMapping.CaptureLayoutOf(Mtl.PixelFormat.Rgba32Float));

	[Test]
	public void An_hdr_engine_takes_its_layer_into_extended_linear_srgb_half_floats()
	{
		using var layer = TestLayer.Create();
		using var engine = Create(layer, hdr: true);

		engine.HdrOutput.ShouldBeTrue();
		layer.PixelFormat.ShouldBe(Mtl.PixelFormat.Rgba16Float);
		layer.WantsExtendedDynamicRange.ShouldBeTrue();
		layer.IsExtendedLinearSrgb.ShouldBeTrue();
	}

	[Test]
	public void An_sdr_engine_leaves_its_layer_in_srgb_bytes()
	{
		using var layer = TestLayer.Create();
		using var engine = Create(layer, hdr: false);

		engine.HdrOutput.ShouldBeFalse();
		layer.PixelFormat.ShouldBe(Mtl.PixelFormat.Bgra8UnormSrgb);
		layer.WantsExtendedDynamicRange.ShouldBeFalse();
	}

	[Test]
	public void An_hdr_layer_frame_captures_to_exr_with_its_highlights()
	{
		using var layer = TestLayer.Create();
		var path = Path.Combine(Path.GetTempPath(), $"kaldra-metal-layer-hdr-{Guid.NewGuid():N}.exr");
		try
		{
			using (var engine = Create(layer, hdr: true))
			{
				engine.DefineTechnique("probe.opaque", new TechniqueDescriptor("probe", HasFragmentPush: true));
				engine.SetGraph(RenderGraph.Define(g =>
				{
					var screen = g.Backbuffer;
					g.Pass("ramp").Writes(screen).Draw(ctx => ctx.FullScreen("probe.opaque", Ramp));
					g.Present(screen);
				}));

				// Asked for before the first frame, so the first drawable the layer makes is one a blit can read. A layer on no
				// screen has only a few drawables and may not get back the ones it presented, so the frames stop once the file
				// is there.
				engine.RequestCapture(path);
				var inputs = new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 };
				for (var frame = 0; frame < 3 && !File.Exists(path); frame++)
					engine.Render(inputs);
			}

			File.Exists(path).ShouldBeTrue("The layer's frame was not captured.");
			var image = ExrReader.Read(path);
			(image.Width, image.Height).ShouldBe((Width, Height));
			var row = Height / 2;
			image.At(0, row, 0).ShouldBe(0f, 0.1f);
			image.At(Width / 2, row, 1).ShouldBe(1f, 0.06f);
			image.At(Width - 1, row, 2).ShouldBe(2f, 0.1f, "An HDR layer's frame should keep the values above 1.");
		}
		finally
		{
			File.Delete(path);
		}
	}

	private static MetalEngine Create(TestLayer layer, bool hdr) =>
		(MetalEngine)new MetalBackend().Create(new MetalSurface(layer.Handle), Width, Height, new EngineSettings { HdrOutput = hdr });

	/// <summary>
	/// A <c>CAMetalLayer</c> of the test's own, on no screen, and what the engine set on it, read back through the
	/// Objective-C runtime. Made only where Metal is: elsewhere the test asking for one is skipped.
	/// </summary>
	private sealed unsafe class TestLayer : IDisposable
	{
		private const string QuartzCore = "/System/Library/Frameworks/QuartzCore.framework/QuartzCore";
		private const string CoreGraphicsFramework = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
		private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

		private TestLayer(nint handle) => Handle = handle;

		public nint Handle { get; private set; }

		public static TestLayer Create()
		{
			if (!OperatingSystem.IsMacOS() || Backends.Available.All(b => b.Name != "Metal"))
				throw new TUnit.Core.Exceptions.SkipTestException("A CAMetalLayer needs a Mac with Metal.");
			NativeLibrary.Load(QuartzCore);
			return new TestLayer(ObjC.AllocInit(ObjC.Class("CAMetalLayer")));
		}

		public Mtl.PixelFormat PixelFormat => (Mtl.PixelFormat)ObjC.SendUInt(Handle, ObjC.Selector("pixelFormat"));

		public bool WantsExtendedDynamicRange =>
			((delegate* unmanaged<nint, nint, byte>)ObjC.MsgSend)(Handle, ObjC.Selector("wantsExtendedDynamicRangeContent")) != 0;

		/// <summary>Whether the layer's colour space is kCGColorSpaceExtendedLinearSRGB, by its name.</summary>
		public bool IsExtendedLinearSrgb
		{
			get
			{
				var space = ObjC.Send(Handle, ObjC.Selector("colorspace"));
				if (space == 0)
					return false;
				var cg = NativeLibrary.Load(CoreGraphicsFramework);
				var getName = (delegate* unmanaged<nint, nint>)NativeLibrary.GetExport(cg, "CGColorSpaceGetName");
				var expected = *(nint*)NativeLibrary.GetExport(cg, "kCGColorSpaceExtendedLinearSRGB");
				var equal = (delegate* unmanaged<nint, nint, byte>)NativeLibrary.GetExport(NativeLibrary.Load(CoreFoundation), "CFEqual");
				var name = getName(space);
				return name != 0 && equal(name, expected) != 0;
			}
		}

		public void Dispose()
		{
			ObjC.Release(Handle);
			Handle = 0;
		}
	}
}
