using System.Runtime.CompilerServices;

using BinaryVibrance.Kaldra.Core.Hosting;

using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>
/// The iPhone and iPad <see cref="IAppHost"/>. <see cref="Run"/> hands the process to UIKit, which makes a
/// <see cref="KaldraAppDelegate"/> and, through it, the scene the app draws in; it never returns, as a desktop host doesn't
/// until the window closes. So an app's <c>Main</c> is the same line here as there.
/// </summary>
public sealed class IOSAppHost : IAppHost
{
#pragma warning disable CA2255 // ModuleInitializer is the intended self-registration hook, matching the backends.
	[ModuleInitializer]
	internal static void Register() => AppHost.Register(new IOSAppHost());
#pragma warning restore CA2255

	// What Run was given, for the scene: UIKit makes the delegates itself, so nothing can be handed to them.
	internal static (IHostedApplication App, string[] Args)? Running { get; private set; }

	public string Name => "iOS";

	public void Run(KaldraApplication app, string[] args)
	{
		// Main's args are empty for an app UIKit starts: the launch arguments (simctl launch's, a debugger's) are the process's own.
		Running = (app, args.Length > 0 ? args : NSProcessInfo.ProcessInfo.Arguments[1..]);
		UIApplication.Main(args, null, typeof(KaldraAppDelegate));
	}
}
