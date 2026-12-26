using System.Runtime.InteropServices;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// Turns on the Vulkan validation layer's synchronisation checks for every engine the tests create; the layer leaves them
/// off by default. What the layer reports fails the test it happens in, whether the test listens for errors or not
/// (<see cref="UnheardErrors"/>), so with these on, a barrier that is missing or that waits for too little fails it, though
/// the picture may still come out right on the machine that drew it.
/// <para>
/// The layer's silence has limits. It doesn't follow memory that two resources share, so it can't vouch for the barrier
/// between two transient targets given the same memory. It takes a shader's atomic for a read alone, so it doesn't report a
/// later read that fails to wait for one. And it sees only what a test draws.
/// </para>
/// </summary>
internal static partial class VulkanSynchronizationChecks
{
	/// <summary>
	/// The layer's settings, as the environment variables it reads them from. The second counts what a shader reads and writes
	/// through its descriptors, found by reading its SPIR-V: without it, writing a texture that a frame in flight still
	/// samples goes unnoticed.
	/// </summary>
	private static readonly string[] Settings = ["VK_LAYER_VALIDATE_SYNC", "VK_LAYER_SYNCVAL_SHADER_ACCESSES_HEURISTIC"];

	/// <summary>
	/// Turn the checks on, for each Vulkan instance created after this. A variable that is set already is left as it is, so
	/// <c>VK_LAYER_VALIDATE_SYNC=0</c> runs the tests without them; <see cref="VulkanSynchronizationChecksTests"/> fails then,
	/// to say so.
	/// </summary>
	internal static void TurnOn()
	{
		foreach (var setting in Settings)
		{
			if (Environment.GetEnvironmentVariable(setting) is not null)
				continue;

			// Everywhere but Windows, .NET keeps a copy of the environment to itself, and the layer reads the process's own.
			if (OperatingSystem.IsWindows())
				Environment.SetEnvironmentVariable(setting, "1");
			else if (SetProcessVariable(setting, "1", overwrite: 0) != 0)
				throw new InvalidOperationException($"Could not set {setting}, so the tests would run without Vulkan's synchronisation checks.");
		}
	}

	[LibraryImport("libc", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
	private static partial int SetProcessVariable(string name, string value, int overwrite);
}
