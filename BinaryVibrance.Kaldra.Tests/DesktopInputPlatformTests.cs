using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Hosting.Desktop;

using Silk.NET.Input;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// The desktop host registers Silk.NET's input platform itself, for NativeAOT, where Silk's discovery by reflection
/// finds none. Needs no window: asked for its help, the host registers its platforms and returns.
/// </summary>
public class DesktopInputPlatformTests
{
	[Test]
	public void The_desktop_host_registers_its_input_platform_without_reflection()
	{
		// Leaves only what the host registers, as under NativeAOT. It holds for the whole process, and Silk throws if its
		// discovery has already run or been turned off, so only one test can do this.
		InputWindowExtensions.ShouldLoadFirstPartyPlatforms(false);

		new DesktopAppHost().Run(new IdleApp(), ["--help"]);

		InputWindowExtensions.Platforms.Count.ShouldBe(1);
	}

	private sealed class IdleApp : KaldraApplication;
}
