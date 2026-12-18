using Foundation;
using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>The one scene a Kaldra app has: it fills a window with a <see cref="KaldraViewController"/> and tells it when the app comes and goes.</summary>
[Register("KaldraSceneDelegate")]
internal sealed class KaldraSceneDelegate : UIResponder, IUIWindowSceneDelegate
{
	// The app and its engine outlive the scene, which iOS can take away from an app in the background and make again.
	private static KaldraViewController? s_controller;

	[Export("window")]
	public UIWindow? Window { get; set; }

	[Export("scene:willConnectToSession:options:")]
	public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
	{
		if (scene is not UIWindowScene windowScene || IOSAppHost.Running is not { } running)
			return;
		s_controller ??= new KaldraViewController(running.App, running.Args);
		Window = new UIWindow(windowScene) { RootViewController = s_controller };
		Window.MakeKeyAndVisible();
		UIApplication.SharedApplication.IdleTimerDisabled = true; // the screen stays on, as on Android
	}

	[Export("sceneWillEnterForeground:")]
	public void WillEnterForeground(UIScene scene) => s_controller?.EnterForeground();

	[Export("sceneDidEnterBackground:")]
	public void DidEnterBackground(UIScene scene) => s_controller?.EnterBackground();

	[Export("sceneDidBecomeActive:")]
	public void DidBecomeActive(UIScene scene) => s_controller?.SetActive(true);

	[Export("sceneWillResignActive:")]
	public void WillResignActive(UIScene scene) => s_controller?.SetActive(false);
}
