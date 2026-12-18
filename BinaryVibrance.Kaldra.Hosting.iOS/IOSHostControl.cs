using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Hosting;

using Foundation;
using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>
/// The app's control channel back to the iOS host: the display scale is the screen's, the clipboard is the system's, and
/// packaged content is in the app's bundle. Every call comes on the main thread, where the app's frames run.
/// </summary>
internal sealed class IOSHostControl(KaldraViewController controller) : IHostControl
{
	private bool _warnedExit;

	// iOS gives an app no way to leave: only the user does that, and Apple turns down an app that ends itself. The request
	// is turned down out loud, the first time, so an app that asks knows why it is still running.
	public void RequestExit()
	{
		if (_warnedExit)
			return;
		_warnedExit = true;
		KaldraLog.Warning("[ios] An app can't close itself on iOS; only the user closes it. The exit request is ignored.");
	}

	public float DisplayScale => controller.DisplayScale;

	public string? GetClipboardText() => UIPasteboard.General.String;

	public bool SetClipboardText(string text)
	{
		UIPasteboard.General.String = text;
		return true;
	}

	// The content folder of the app's bundle, where the Kaldra SDK packs an app's KaldraContent.
	public Stream OpenContent(string path)
	{
		var file = Path.Combine(NSBundle.MainBundle.BundlePath, "content", path);
		if (!File.Exists(file))
			throw new FileNotFoundException($"The app has no content at '{path}' (looked in the bundle's content folder).", path);
		return File.OpenRead(file);
	}
}
