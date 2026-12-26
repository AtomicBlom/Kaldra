using System.Runtime.CompilerServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Metal;
using BinaryVibrance.Kaldra.Backend.Vulkan;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// Registers every backend the tests reference before any test runs, as an app's generated bootstrap does: each
/// backend's module initializer adds it to <c>Backends.Available</c> only where its own probe finds it supported. So
/// the GPU tests run on Vulkan and DirectX 12 on Windows, on Vulkan on Linux, and on Metal on a Mac.
/// </summary>
internal static class TestBackends
{
	[ModuleInitializer]
	internal static void Register()
	{
		UnheardErrors.Listen();

		VulkanSynchronizationChecks.TurnOn();
		RuntimeHelpers.RunModuleConstructor(typeof(VulkanBackend).Module.ModuleHandle);
		RuntimeHelpers.RunModuleConstructor(typeof(DirectX12Backend).Module.ModuleHandle);
		RuntimeHelpers.RunModuleConstructor(typeof(MetalBackend).Module.ModuleHandle);
	}
}
