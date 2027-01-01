using BinaryVibrance.Kaldra.Core.Hosting;
using Silk.NET.Maths;

namespace BinaryVibrance.Kaldra.Hosting.Desktop;

/// <summary>
/// Has the window stand as the app asks: an ordinary window, borderless over the whole of the screen it is on, or with that screen
/// to itself. An ordinary window comes back where it was, at the size it had, maximized if it was.
/// </summary>
internal sealed class WindowPlacement(IWindowFrame frame)
{
	private WindowMode? _asked;
	private Rectangle<int> _place;
	private bool _wasMaximized;

	/// <summary>The modes there are: a window that can't be placed can't be put over a screen either, so there it isn't borderless.</summary>
	public IReadOnlyList<WindowMode> Modes { get; } = frame.CanBePlaced ? Enum.GetValues<WindowMode>() : [WindowMode.Windowed, WindowMode.Fullscreen];

	public WindowMode Mode { get; private set; }

	/// <summary>Have <see cref="Update"/> do it: the window's new size reaches the engine at once, which mustn't be in the middle of a frame.</summary>
	public void Ask(WindowMode mode) => _asked = mode;

	/// <summary>
	/// Show a window that hasn't been yet, as the app asks, so that no ordinary one is seen before one that fills its screen. Borderless
	/// comes to fullscreen where it can't be had.
	/// </summary>
	public void Open(WindowMode mode, Action show)
	{
		// GLFW brings a window to the front as it shows it, and doesn't as it gives it a screen of its own
		if (mode != WindowMode.Windowed && Modes.Contains(WindowMode.Borderless))
			Set(WindowMode.Borderless);
		show();
		Set(Modes.Contains(mode) ? mode : WindowMode.Fullscreen);
	}

	/// <summary>Between two frames, do what was asked for since the last time.</summary>
	public void Update()
	{
		if (_asked is not { } mode)
			return;
		_asked = null;
		Set(mode);
	}

	public void Set(WindowMode mode)
	{
		var screens = frame.Screens;
		if (mode == Mode || screens.Count == 0)
			return;
		var screen = MostlyOn(frame.Place, screens);
		if (Mode == WindowMode.Windowed)
		{
			_wasMaximized = frame.IsMaximized;
			if (_wasMaximized)
				frame.Restore();
			_place = frame.Place;
		}

		switch (mode)
		{
			case WindowMode.Windowed:
				// The border last, as one around a window of the screen's size makes that smaller, and the picture is sized twice
				frame.MoveTo(screens.Any(IsOver) ? _place : Centred(_place.Size, screens[screen]));
				frame.SetBorder(true);
				if (_wasMaximized)
					frame.Maximize();
				break;
			case WindowMode.Borderless:
				frame.SetBorder(false);
				frame.MoveTo(screens[screen]);
				break;
			case WindowMode.Fullscreen:
				frame.TakeScreen(screen);
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(mode), mode, "The desktop's window has no such mode.");
		}
		Mode = mode;
	}

	/// <summary>Whether the middle of the ordinary window is on a screen: the one that it was on can have been unplugged since.</summary>
	private bool IsOver(Rectangle<int> screen) => screen.Contains(_place.Origin + _place.Size / 2);

	private static Rectangle<int> Centred(Vector2D<int> size, Rectangle<int> screen) => new(screen.Origin + (screen.Size - size) / 2, size);

	/// <summary>The screen that has the most of a window, or the main one if none has any.</summary>
	private static int MostlyOn(Rectangle<int> place, IReadOnlyList<Rectangle<int>> screens)
	{
		var (most, widest) = (0, 0L);
		for (var i = 0; i < screens.Count; i++)
		{
			var shared = Vector2D.Min(place.Max, screens[i].Max) - Vector2D.Max(place.Origin, screens[i].Origin);
			var area = (long)Math.Max(0, shared.X) * Math.Max(0, shared.Y);
			if (area > widest)
				(most, widest) = (i, area);
		}
		return most;
	}
}
