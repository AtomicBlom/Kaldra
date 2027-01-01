namespace BinaryVibrance.Kaldra.Core.Hosting;

/// <summary>How an app's window stands on the screen (see <see cref="IHostControl.SetWindowMode"/>).</summary>
public enum WindowMode
{
	/// <summary>An ordinary window, with a border and a title bar. In a browser, the page among the browser's own bars.</summary>
	Windowed,

	/// <summary>
	/// A window without a border that covers the whole of its screen. Other windows can go in front of it, and it stays where it is
	/// while the user works in them.
	/// </summary>
	Borderless,

	/// <summary>The screen is the app's own. On the desktop its window is in front of every other, and is minimized when the user goes to one of them.</summary>
	Fullscreen,
}
