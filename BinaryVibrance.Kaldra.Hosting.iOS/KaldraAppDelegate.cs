using Foundation;
using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>The application delegate of a Kaldra app, which only says that its scenes are <see cref="KaldraSceneDelegate"/>'s.</summary>
[Register("KaldraAppDelegate")]
internal sealed class KaldraAppDelegate : UIApplicationDelegate
{
	public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions) => true;

	public override UISceneConfiguration GetConfiguration(UIApplication application, UISceneSession connectingSceneSession, UISceneConnectionOptions options) =>
		new("Kaldra", connectingSceneSession.Role) { DelegateType = typeof(KaldraSceneDelegate) };
}
