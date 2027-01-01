using Silk.NET.Maths;

namespace BinaryVibrance.Kaldra.Hosting.Desktop;

/// <summary>
/// What <see cref="WindowPlacement"/> asks of the platform's window. Every place is that of what the window shows, without its
/// border, in the coordinates of the whole desktop.
/// </summary>
internal interface IWindowFrame
{
	Rectangle<int> Place { get; }

	/// <summary>Where each of the desktop's screens is, the main one first.</summary>
	IReadOnlyList<Rectangle<int>> Screens { get; }

	/// <summary>Whether the window can be put in a place. On Wayland only the desktop does that.</summary>
	bool CanBePlaced { get; }

	bool IsMaximized { get; }

	void Maximize();

	/// <summary>Have a maximized window be as it was before.</summary>
	void Restore();

	void SetBorder(bool hasBorder);

	/// <summary>Move the window and size it, in one step. It gives back the screen that it had to itself, if it had one.</summary>
	void MoveTo(Rectangle<int> place);

	/// <summary>Have one of <see cref="Screens"/> be the window's own, in the video mode it is in.</summary>
	void TakeScreen(int screen);
}
