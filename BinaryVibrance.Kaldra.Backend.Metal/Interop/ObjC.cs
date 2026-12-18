using System.Runtime.InteropServices;
using System.Text;

namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// The Objective-C runtime, reached through its C entry points. Every Metal call is a message: <see cref="MsgSend"/> is
/// <c>objc_msgSend</c>'s address, which a caller casts to a function pointer of the method's own C signature
/// (receiver, selector, then the arguments). On arm64 that one entry point serves every signature, struct arguments and
/// returns included, so there is no <c>_stret</c> variant to choose. The <c>Send</c> helpers spell the signatures most
/// methods share; a method with any other casts <see cref="MsgSend"/> itself.
/// </summary>
internal static unsafe class ObjC
{
	private const string ObjCLibrary = "/usr/lib/libobjc.A.dylib";

	private static readonly nint Library = NativeLibrary.Load(ObjCLibrary);

	/// <summary><c>objc_msgSend</c>, to cast to the signature of the method sent.</summary>
	public static readonly nint MsgSend = NativeLibrary.GetExport(Library, "objc_msgSend");

	private static readonly delegate* unmanaged<byte*, nint> GetClassFn = (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(Library, "objc_getClass");
	private static readonly delegate* unmanaged<byte*, nint> RegisterNameFn = (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(Library, "sel_registerName");
	private static readonly delegate* unmanaged<nint> PoolPushFn = (delegate* unmanaged<nint>)NativeLibrary.GetExport(Library, "objc_autoreleasePoolPush");
	private static readonly delegate* unmanaged<nint, void> PoolPopFn = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(Library, "objc_autoreleasePoolPop");

	private static readonly nint SelRetain = Selector("retain");
	private static readonly nint SelRelease = Selector("release");
	private static readonly nint SelAlloc = Selector("alloc");
	private static readonly nint SelInit = Selector("init");
	private static readonly nint SelUtf8String = Selector("UTF8String");
	private static readonly nint SelInitWithBytes = Selector("initWithBytes:length:encoding:");
	private static readonly nint SelLocalizedDescription = Selector("localizedDescription");
	private static readonly nint SelRespondsToSelector = Selector("respondsToSelector:");
	private static readonly nint NSStringClass = Class("NSString");

	private const nuint NSUTF8StringEncoding = 4;

	/// <summary>A class by name, or throw when the runtime has none (its framework is not loaded).</summary>
	public static nint Class(string name)
	{
		var bytes = Utf8Z(name);
		fixed (byte* p = bytes)
		{
			var cls = GetClassFn(p);
			return cls != 0 ? cls : throw new MetalException($"The Objective-C runtime has no class '{name}'.");
		}
	}

	/// <summary>A selector by name. Registered once per name by the runtime, so callers keep it in a static.</summary>
	public static nint Selector(string name)
	{
		var bytes = Utf8Z(name);
		fixed (byte* p = bytes)
			return RegisterNameFn(p);
	}

	public static nint Send(nint receiver, nint selector) =>
		((delegate* unmanaged<nint, nint, nint>)MsgSend)(receiver, selector);

	public static nint Send(nint receiver, nint selector, nint a) =>
		((delegate* unmanaged<nint, nint, nint, nint>)MsgSend)(receiver, selector, a);

	public static nint Send(nint receiver, nint selector, nuint a) =>
		((delegate* unmanaged<nint, nint, nuint, nint>)MsgSend)(receiver, selector, a);

	public static void SendVoid(nint receiver, nint selector) =>
		((delegate* unmanaged<nint, nint, void>)MsgSend)(receiver, selector);

	public static void SendVoid(nint receiver, nint selector, nint a) =>
		((delegate* unmanaged<nint, nint, nint, void>)MsgSend)(receiver, selector, a);

	public static void SendVoid(nint receiver, nint selector, nuint a) =>
		((delegate* unmanaged<nint, nint, nuint, void>)MsgSend)(receiver, selector, a);

	public static void SendVoid(nint receiver, nint selector, bool a) =>
		((delegate* unmanaged<nint, nint, byte, void>)MsgSend)(receiver, selector, a ? (byte)1 : (byte)0);

	public static void SendVoid(nint receiver, nint selector, double a) =>
		((delegate* unmanaged<nint, nint, double, void>)MsgSend)(receiver, selector, a);

	public static void SendVoid(nint receiver, nint selector, float a) =>
		((delegate* unmanaged<nint, nint, float, void>)MsgSend)(receiver, selector, a);

	/// <summary>The common setter-at-index shape: <c>setX:atIndex:</c>.</summary>
	public static void SendVoid(nint receiver, nint selector, nint a, nuint index) =>
		((delegate* unmanaged<nint, nint, nint, nuint, void>)MsgSend)(receiver, selector, a, index);

	/// <summary>The buffer-binding shape: <c>setXBuffer:offset:atIndex:</c>.</summary>
	public static void SendVoid(nint receiver, nint selector, nint a, nuint offset, nuint index) =>
		((delegate* unmanaged<nint, nint, nint, nuint, nuint, void>)MsgSend)(receiver, selector, a, offset, index);

	public static nuint SendUInt(nint receiver, nint selector) =>
		((delegate* unmanaged<nint, nint, nuint>)MsgSend)(receiver, selector);

	public static bool SendBool(nint receiver, nint selector, nuint a) =>
		((delegate* unmanaged<nint, nint, nuint, byte>)MsgSend)(receiver, selector, a) != 0;

	public static bool SendBool(nint receiver, nint selector, nint a) =>
		((delegate* unmanaged<nint, nint, nint, byte>)MsgSend)(receiver, selector, a) != 0;

	/// <summary>Whether <paramref name="receiver"/> implements <paramref name="selector"/>: sending one it doesn't raises
	/// an Objective-C exception, which ends the process, so a method newer than the system is asked about first.</summary>
	public static bool RespondsTo(nint receiver, nint selector) => SendBool(receiver, SelRespondsToSelector, selector);

	public static nint Retain(nint obj) => obj == 0 ? 0 : Send(obj, SelRetain);

	public static void Release(nint obj)
	{
		if (obj != 0)
			SendVoid(obj, SelRelease);
	}

	/// <summary><c>[[cls alloc] init]</c>: an owned object, released by the caller.</summary>
	public static nint AllocInit(nint cls) => Send(Send(cls, SelAlloc), SelInit);

	/// <summary>Open an autorelease pool; what Metal hands back autoreleased (a command buffer, an encoder, a drawable)
	/// lives until the matching <see cref="PopPool"/>.</summary>
	public static nint PushPool() => PoolPushFn();

	public static void PopPool(nint pool) => PoolPopFn(pool);

	/// <summary>An owned <c>NSString</c> of <paramref name="text"/>, released by the caller.</summary>
	public static nint NewString(string text)
	{
		var bytes = Encoding.UTF8.GetBytes(text);
		var allocated = Send(NSStringClass, SelAlloc);
		fixed (byte* p = bytes)
			return ((delegate* unmanaged<nint, nint, byte*, nuint, nuint, nint>)MsgSend)(allocated, SelInitWithBytes, p, (nuint)bytes.Length, NSUTF8StringEncoding);
	}

	/// <summary>The text of an <c>NSString</c>, or null for a null one.</summary>
	public static string? ToManaged(nint nsString)
	{
		if (nsString == 0)
			return null;
		var utf8 = ((delegate* unmanaged<nint, nint, byte*>)MsgSend)(nsString, SelUtf8String);
		return Marshal.PtrToStringUTF8((nint)utf8);
	}

	/// <summary>An <c>NSError</c>'s localized description, or a placeholder when there is no error object.</summary>
	public static string Describe(nint nsError) =>
		nsError == 0 ? "(no error object)" : ToManaged(Send(nsError, SelLocalizedDescription)) ?? "(no description)";

	/// <summary>Set an object's <c>label</c> (Xcode's frame capture shows it), with a string made and released here.</summary>
	public static void SetLabel(nint obj, string label)
	{
		var text = NewString(label);
		SendVoid(obj, SelSetLabel, text);
		Release(text);
	}

	private static readonly nint SelSetLabel = Selector("setLabel:");

	private static byte[] Utf8Z(string text)
	{
		var bytes = new byte[Encoding.UTF8.GetByteCount(text) + 1];
		Encoding.UTF8.GetBytes(text, bytes);
		return bytes;
	}
}
