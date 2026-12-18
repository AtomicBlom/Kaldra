using System.Runtime.InteropServices;

namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// The few CoreGraphics C functions the backend calls, reached by their exported names as <see cref="ObjC"/> reaches the
/// Objective-C runtime: colour spaces for a <c>CAMetalLayer</c>. The framework loads the first time one is called, which
/// only HDR output into a layer does.
/// </summary>
internal static unsafe class CoreGraphics
{
	private const string Framework = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

	private static readonly nint Library = NativeLibrary.Load(Framework);

	private static readonly delegate* unmanaged<nint, nint> CreateWithNameFn = (delegate* unmanaged<nint, nint>)NativeLibrary.GetExport(Library, "CGColorSpaceCreateWithName");
	private static readonly delegate* unmanaged<nint, void> ReleaseFn = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(Library, "CGColorSpaceRelease");

	/// <summary>
	/// A new <c>CGColorSpace</c> of <c>kCGColorSpaceExtendedLinearSRGB</c>, released by the caller with
	/// <see cref="ReleaseColorSpace"/>: sRGB's primaries and white point, linear, with values below 0 and above 1 kept. A
	/// layer in it shows 1.0 as the display's SDR white and what lies above as the headroom the display has.
	/// </summary>
	public static nint CreateExtendedLinearSrgbColorSpace()
	{
		// The name is a CFStringRef constant the framework exports: the export is the address of the variable holding it.
		var name = *(nint*)NativeLibrary.GetExport(Library, "kCGColorSpaceExtendedLinearSRGB");
		var space = CreateWithNameFn(name);
		return space != 0 ? space : throw new MetalException("CoreGraphics made no colour space for kCGColorSpaceExtendedLinearSRGB.");
	}

	/// <summary>Release a colour space this made; an object that keeps it, such as a layer, has retained its own.</summary>
	public static void ReleaseColorSpace(nint space)
	{
		if (space != 0)
			ReleaseFn(space);
	}
}
