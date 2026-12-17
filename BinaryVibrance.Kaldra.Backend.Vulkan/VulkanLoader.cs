using System.Runtime.InteropServices;

using Silk.NET.Core.Contexts;
using Silk.NET.Vulkan;

namespace BinaryVibrance.Kaldra.Backend.Vulkan;

/// <summary>
/// Finds Vulkan on the platform the backend runs on. Everywhere but iOS that is Silk.NET's own search for the system's
/// Vulkan loader.
/// </summary>
/// <remarks>
/// iOS has no Vulkan of its own: the app links MoltenVK, so its functions are in the process already. Silk.NET looks for
/// them there by loading a library with no name, which .NET refuses, so this asks the running program for them itself.
/// </remarks>
internal static class VulkanLoader
{
	private const string EntryPoint = "vkGetInstanceProcAddr";

	/// <summary>The Vulkan API. Throws when the platform has none.</summary>
	public static Vk GetApi() => OperatingSystem.IsIOS() ? FromProgram() : Vk.GetApi();

	private static Vk FromProgram()
	{
		var program = NativeLibrary.GetMainProgramHandle();
		if (!NativeLibrary.TryGetExport(program, EntryPoint, out _))
			throw new VulkanException($"The app has no {EntryPoint}: it doesn't link MoltenVK, which is the only Vulkan on iOS.");

		// What Vk.GetApi makes: what the library exports first, then what the device or instance answers for.
		var context = new MultiNativeContext(
			new LamdaNativeContext(name => NativeLibrary.TryGetExport(program, name, out var address) ? address : 0), null);
		var vk = new Vk(context);
		context.Contexts[1] = new LamdaNativeContext(name =>
		{
			if (name.EndsWith("ProcAddr", StringComparison.Ordinal))
				return 0;
			nint address = vk.GetDeviceProcAddr(vk.CurrentDevice.GetValueOrDefault(), name);
			return address != 0 ? address : vk.GetInstanceProcAddr(vk.CurrentInstance.GetValueOrDefault(), name);
		});
		return vk;
	}
}
