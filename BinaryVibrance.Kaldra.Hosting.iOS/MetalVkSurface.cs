using System.Runtime.InteropServices;

using CoreAnimation;
using Silk.NET.Core.Contexts;
using Silk.NET.Core.Native;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>
/// The Vulkan backend's view of a Metal layer: an <see cref="IVkSurface"/> over a <see cref="CAMetalLayer"/>, so the backend
/// comes up on iOS exactly as it does on a desktop window, naming no Apple type. It asks for <c>VK_KHR_surface</c> and
/// <c>VK_EXT_metal_surface</c>, and makes the surface with MoltenVK's <c>vkCreateMetalSurfaceEXT</c>.
/// </summary>
internal sealed unsafe class MetalVkSurface(CAMetalLayer layer) : IVkSurface
{
	// VK_STRUCTURE_TYPE_METAL_SURFACE_CREATE_INFO_EXT
	private const int MetalSurfaceCreateInfoType = 1000217000;

	// The two instance extensions as one array of null-terminated UTF-8 names, made once: the backend reads them during
	// instance creation and keeps no pointer into them.
	private static readonly nint Extensions = BuildExtensionNames("VK_KHR_surface", "VK_EXT_metal_surface");

	public VkNonDispatchableHandle Create<T>(VkHandle instance, T* allocator)
		where T : unmanaged
	{
		// The app links MoltenVK, so its functions are the program's own.
		var create = (delegate* unmanaged<nint, MetalSurfaceCreateInfo*, void*, ulong*, int>)NativeLibrary.GetExport(
			NativeLibrary.GetMainProgramHandle(), "vkCreateMetalSurfaceEXT");
		var info = new MetalSurfaceCreateInfo { SType = MetalSurfaceCreateInfoType, Layer = layer.Handle };
		ulong surface;
		var result = create(instance.Handle, &info, allocator, &surface);
		GC.KeepAlive(layer);
		if (result != 0)
			throw new InvalidOperationException($"vkCreateMetalSurfaceEXT failed: VkResult {result}.");
		return new VkNonDispatchableHandle(surface);
	}

	public byte** GetRequiredExtensions(out uint count)
	{
		count = 2;
		return (byte**)Extensions;
	}

	private static nint BuildExtensionNames(params string[] names)
	{
		var array = (byte**)NativeMemory.Alloc((nuint)names.Length, (nuint)sizeof(byte*));
		for (var i = 0; i < names.Length; i++)
			array[i] = (byte*)Marshal.StringToCoTaskMemUTF8(names[i]);
		return (nint)array;
	}

	// VkMetalSurfaceCreateInfoEXT: sType, pNext, flags, pLayer. Sequential layout pads it as the C struct is padded.
	[StructLayout(LayoutKind.Sequential)]
	private struct MetalSurfaceCreateInfo
	{
		public int SType;
		public void* PNext;
		public uint Flags;
		public nint Layer;
	}
}
