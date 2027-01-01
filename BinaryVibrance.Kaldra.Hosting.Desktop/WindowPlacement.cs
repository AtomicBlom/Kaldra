using BinaryVibrance.Kaldra.Core.Hosting;
using Silk.NET.Maths;

namespace BinaryVibrance.Kaldra.Hosting.Desktop;

/// <summary>
/// Has the window stand as the app asks: an ordinary window, borderless over the whole of the screen it is on, or with that screen
/// to itself. An ordinary window comes back where it was, at the size it had, maximized if it was. One that fills a screen goes on
/// doing so when screens come and go.
/// </summary>
internal sealed class WindowPlacement
{
	private readonly IWindowFrame _frame;
	private WindowMode? _asked;
	private Rectangle<int> _place;
	private bool _wasMaximized;

	public WindowPlacement(IWindowFrame frame)
	{
		_frame = frame;
		Modes = frame.CanBePlaced ? Enum.GetValues<WindowMode>() : [WindowMode.Windowed, WindowMode.Fullscreen];
		Remember();
		frame.Moved += Remember;
		// A screen that is unplugged, or only turned off, leaves its window an ordinary one or off every other. What the app has
		// asked for meanwhile comes first
		frame.ScreensChanged += () => _asked ??= Mode;
	}

	/// <summary>The modes there are: a window that can't be placed can't be put over a screen either, so there it isn't borderless.</summary>
	public IReadOnlyList<WindowMode> Modes { get; }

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

	/// <summary>Have the window stand so. One that fills its screen already is put over the screen that it is on by now.</summary>
	public void Set(WindowMode mode)
	{
		var screens = _frame.Screens;
		if (screens.Count == 0 || (mode == WindowMode.Windowed && Mode == WindowMode.Windowed))
			return;
		var screen = MostlyOn(_frame.Place, screens);
		if (Mode == WindowMode.Windowed)
		{
			_wasMaximized = _frame.IsMaximized;
			if (_wasMaximized)
				_frame.Restore();
			Remember();
		}

		// Before the window is touched: where it goes from here is an ordinary window's place only if it is to be one
		Mode = mode;
		switch (mode)
		{
			case WindowMode.Windowed:
				// The border last, as one around a window of the screen's size makes that smaller, and the picture is sized twice
				_frame.MoveTo(CanComeBackTo(screen, screens) ? _place : Centred(_place.Size, screens[screen]));
				_frame.SetBorder(true);
				if (_wasMaximized)
					_frame.Maximize();
				break;
			case WindowMode.Borderless:
				_frame.SetBorder(false);
				_frame.MoveTo(screens[screen]);
				break;
			case WindowMode.Fullscreen:
				_frame.TakeScreen(screen);
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(mode), mode, "The desktop's window has no such mode.");
		}
	}

	/// <summary>
	/// Keep the place of an ordinary window, as it moves. A maximized one can't be asked for the place it would go back to, and on Linux
	/// it is still maximized right after it was asked not to be.
	/// </summary>
	private void Remember()
	{
		if (Mode == WindowMode.Windowed && !_frame.IsMaximized)
			_place = _frame.Place;
	}

	/// <summary>
	/// Whether the middle of the ordinary window is on a screen: the one that it was on can have been unplugged since. One that was
	/// maximized has to be on the screen that it filled, as that is where it is maximized again.
	/// </summary>
	private bool CanComeBackTo(int screen, IReadOnlyList<Rectangle<int>> screens) =>
		screens.Any(one => one.Contains(_place.Origin + _place.Size / 2)) && (!_wasMaximized || MostlyOn(_place, screens) == screen);

	/// <summary>In the middle of a screen, and small enough for its title bar to be on it as well.</summary>
	private static Rectangle<int> Centred(Vector2D<int> size, Rectangle<int> screen)
	{
		size = Vector2D.Min(size, screen.Size * 7 / 8);
		return new(screen.Origin + (screen.Size - size) / 2, size);
	}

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
