namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// A <c>CAMetalLayer</c>, the host's, and the drawables it hands out: each frame draws into one drawable's texture and
/// presents it. The layer holds a small pool of drawables (three by default); <see cref="NextDrawable"/> waits for one
/// the display has finished with.
/// </summary>
internal readonly struct MetalLayer(nint handle)
{
	private static readonly nint SelSetDevice = ObjC.Selector("setDevice:");
	private static readonly nint SelSetPixelFormat = ObjC.Selector("setPixelFormat:");
	private static readonly nint SelSetDrawableSize = ObjC.Selector("setDrawableSize:");
	private static readonly nint SelSetFramebufferOnly = ObjC.Selector("setFramebufferOnly:");
	private static readonly nint SelSetColorspace = ObjC.Selector("setColorspace:");
	private static readonly nint SelSetWantsExtendedDynamicRangeContent = ObjC.Selector("setWantsExtendedDynamicRangeContent:");
	private static readonly nint SelNextDrawable = ObjC.Selector("nextDrawable");
	private static readonly nint SelTexture = ObjC.Selector("texture");

	public nint Handle { get; } = handle;

	public void SetDevice(MtlDevice device) => ObjC.SendVoid(Handle, SelSetDevice, device.Handle);

	public void SetPixelFormat(Mtl.PixelFormat format) => ObjC.SendVoid(Handle, SelSetPixelFormat, (nuint)format);

	public unsafe void SetDrawableSize(int width, int height) =>
		((delegate* unmanaged<nint, nint, Mtl.CGSize, void>)ObjC.MsgSend)(Handle, SelSetDrawableSize, new Mtl.CGSize(width, height));

	/// <summary>Whether the drawables are only ever drawn into. False lets a frame capture copy out of one.</summary>
	public void SetFramebufferOnly(bool only) => ObjC.SendVoid(Handle, SelSetFramebufferOnly, only);

	/// <summary>
	/// Whether the layer can show extended dynamic range: <c>wantsExtendedDynamicRangeContent</c> is iOS 16's and macOS
	/// 10.11's, and a layer on an earlier system has no such property to set.
	/// </summary>
	public bool CanShowExtendedRange => ObjC.RespondsTo(Handle, SelSetWantsExtendedDynamicRangeContent) && ObjC.RespondsTo(Handle, SelSetColorspace);

	/// <summary>
	/// Show the drawables as extended linear sRGB, values above 1 brighter than SDR white as far as the display's headroom
	/// goes: the layer's colour space set to <c>kCGColorSpaceExtendedLinearSRGB</c> and its
	/// <c>wantsExtendedDynamicRangeContent</c> on. Only where <see cref="CanShowExtendedRange"/>, and with a half-float
	/// pixel format, which keeps values above 1.
	/// </summary>
	public void ShowExtendedRange()
	{
		var space = CoreGraphics.CreateExtendedLinearSrgbColorSpace();
		ObjC.SendVoid(Handle, SelSetColorspace, space); // the layer retains it
		CoreGraphics.ReleaseColorSpace(space);
		ObjC.SendVoid(Handle, SelSetWantsExtendedDynamicRangeContent, true);
	}

	/// <summary>The next drawable, autoreleased, or zero when none came free in time (the layer gives up after a second).</summary>
	public nint NextDrawable() => ObjC.Send(Handle, SelNextDrawable);

	/// <summary>The texture of a drawable <see cref="NextDrawable"/> returned.</summary>
	public static nint DrawableTexture(nint drawable) => ObjC.Send(drawable, SelTexture);
}
