using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Hosting.Desktop;
using Silk.NET.Maths;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// How the desktop host goes from one <see cref="WindowMode"/> to another: on the screen that the window is on, and back to where
/// the ordinary window was. Driven with a window that is only its numbers, so none opens.
/// </summary>
public class WindowPlacementTests
{
	private static readonly Rectangle<int> Main = new(0, 0, 2560, 1440);
	private static readonly Rectangle<int> Beside = new(2560, 200, 1920, 1080);
	private static readonly Rectangle<int> OnMain = new(300, 200, 1280, 720);
	private static readonly Rectangle<int> OnBeside = new(2700, 300, 1000, 600);

	[Test]
	[Arguments(WindowMode.Borderless)]
	[Arguments(WindowMode.Fullscreen)]
	public void An_ordinary_window_comes_back_where_it_was(WindowMode mode)
	{
		var frame = new PretendWindow(OnMain);
		var placement = new WindowPlacement(frame);

		placement.Set(mode);
		frame.Place.ShouldBe(Main);
		frame.HasScreen.ShouldBe(mode == WindowMode.Fullscreen);

		placement.Set(WindowMode.Windowed);
		frame.Place.ShouldBe(OnMain);
		(frame.HasBorder, frame.HasScreen).ShouldBe((true, false));
		placement.Mode.ShouldBe(WindowMode.Windowed);
	}

	[Test]
	[Arguments(WindowMode.Borderless, WindowMode.Fullscreen)]
	[Arguments(WindowMode.Fullscreen, WindowMode.Borderless)]
	public void It_fills_the_screen_it_is_on_and_still_comes_back_from_the_second_of_two(WindowMode first, WindowMode second)
	{
		var frame = new PretendWindow(OnBeside);
		var placement = new WindowPlacement(frame);

		foreach (var mode in (WindowMode[])[first, second])
		{
			placement.Set(mode);
			frame.Place.ShouldBe(Beside);
			frame.HasScreen.ShouldBe(mode == WindowMode.Fullscreen);
		}

		placement.Set(WindowMode.Windowed);
		frame.Place.ShouldBe(OnBeside);
		(frame.HasBorder, frame.HasScreen).ShouldBe((true, false));
	}

	[Test]
	public void The_screen_with_the_most_of_a_window_across_two_is_the_one_it_fills()
	{
		var frame = new PretendWindow(new Rectangle<int>(2300, 300, 1000, 600));
		new WindowPlacement(frame).Set(WindowMode.Borderless);
		frame.Place.ShouldBe(Beside);
	}

	[Test]
	public void A_maximized_window_comes_back_maximized_and_restores_to_where_it_was()
	{
		var frame = new PretendWindow(OnMain);
		frame.Maximize();
		var placement = new WindowPlacement(frame);

		placement.Set(WindowMode.Borderless);
		(frame.IsMaximized, frame.Place).ShouldBe((false, Main));

		placement.Set(WindowMode.Windowed);
		frame.IsMaximized.ShouldBeTrue();
		frame.Restore();
		frame.Place.ShouldBe(OnMain);
	}

	[Test]
	public void A_window_whose_screen_is_gone_comes_back_in_the_middle_of_another()
	{
		var frame = new PretendWindow(OnBeside);
		var placement = new WindowPlacement(frame);
		placement.Set(WindowMode.Borderless);

		frame.Screens = [Main];
		placement.Set(WindowMode.Windowed);
		frame.Place.ShouldBe(new Rectangle<int>(780, 420, 1000, 600));
	}

	[Test]
	public void A_window_too_large_for_the_screen_that_is_left_has_its_title_bar_on_it()
	{
		var frame = new PretendWindow(new Rectangle<int>(100, 100, 2400, 1300));
		var placement = new WindowPlacement(frame);
		placement.Set(WindowMode.Borderless);

		frame.Screens = [Beside];
		placement.Set(WindowMode.Windowed);
		Beside.Contains(frame.Place).ShouldBeTrue();
		(frame.Place.Origin.Y - Beside.Origin.Y).ShouldBeGreaterThan(40);
	}

	[Test]
	[Arguments(WindowMode.Borderless)]
	[Arguments(WindowMode.Fullscreen)]
	public void One_whose_screen_is_unplugged_fills_another_and_still_comes_back(WindowMode mode)
	{
		var frame = new PretendWindow(OnBeside);
		var placement = new WindowPlacement(frame);
		placement.Set(mode);

		frame.ChangeScreens(Main);
		placement.Update();
		(placement.Mode, frame.Place, frame.HasScreen).ShouldBe((mode, Main, mode == WindowMode.Fullscreen));

		placement.Set(WindowMode.Windowed);
		(frame.Place.Size, frame.HasBorder, frame.HasScreen).ShouldBe((OnBeside.Size, true, false));
	}

	[Test]
	public void What_the_app_asked_for_comes_before_filling_a_screen_again()
	{
		var frame = new PretendWindow(OnMain);
		var placement = new WindowPlacement(frame);
		placement.Set(WindowMode.Fullscreen);

		placement.Ask(WindowMode.Windowed);
		frame.ChangeScreens(Main);
		placement.Update();
		(placement.Mode, frame.Place).ShouldBe((WindowMode.Windowed, OnMain));
	}

	[Test]
	public void An_ordinary_window_is_left_alone_as_screens_come_and_go()
	{
		var frame = new PretendWindow(OnMain);
		var placement = new WindowPlacement(frame);

		frame.ChangeScreens(Main);
		placement.Update();
		(frame.Place, frame.Moves).ShouldBe((OnMain, 0));
	}

	[Test]
	[Arguments(WindowMode.Borderless)]
	[Arguments(WindowMode.Fullscreen)]
	public void A_maximized_window_restores_to_where_it_was_on_a_desktop_that_takes_its_time_too(WindowMode mode)
	{
		var frame = new PretendWindow(OnMain) { RestoresLater = true };
		var placement = new WindowPlacement(frame);
		frame.Maximize();

		placement.Set(mode);
		frame.Place.ShouldBe(Main);

		placement.Set(WindowMode.Windowed);
		frame.IsMaximized.ShouldBeTrue();
		frame.Restore();
		frame.Settle();
		frame.Place.ShouldBe(OnMain);
	}

	[Test]
	public void A_maximized_window_comes_back_on_the_screen_that_it_filled()
	{
		var frame = new PretendWindow(OnMain) { RestoresLater = true };
		var placement = new WindowPlacement(frame);
		frame.Maximize(Beside);

		placement.Set(WindowMode.Fullscreen);
		frame.Place.ShouldBe(Beside);

		placement.Set(WindowMode.Windowed);
		(frame.IsMaximized, frame.Place).ShouldBe((true, Beside));
	}

	[Test]
	public void What_is_asked_for_is_done_between_frames_and_only_the_last_of_it()
	{
		var frame = new PretendWindow(OnMain);
		var placement = new WindowPlacement(frame);

		placement.Ask(WindowMode.Fullscreen);
		placement.Ask(WindowMode.Borderless);
		frame.Place.ShouldBe(OnMain);
		placement.Mode.ShouldBe(WindowMode.Windowed);

		placement.Update();
		placement.Update();
		placement.Mode.ShouldBe(WindowMode.Borderless);
		frame.Moves.ShouldBe(1);
	}

	[Test]
	[Arguments(WindowMode.Windowed, true)]
	[Arguments(WindowMode.Borderless, false)]
	[Arguments(WindowMode.Fullscreen, false)]
	public void It_opens_as_it_was_asked_to_and_no_ordinary_window_is_seen_before_one_that_fills_its_screen(WindowMode mode, bool hasBorder)
	{
		var frame = new PretendWindow(OnMain);
		var placement = new WindowPlacement(frame);
		var seen = new List<bool>();

		placement.Open(mode, () => seen.Add(frame.HasBorder));

		seen.ShouldBe([hasBorder]);
		placement.Mode.ShouldBe(mode);
		frame.Place.ShouldBe(mode == WindowMode.Windowed ? OnMain : Main);
	}

	[Test]
	public void A_window_that_only_the_desktop_can_place_is_not_offered_borderless_and_opens_fullscreen_for_it()
	{
		var frame = new PretendWindow(OnMain) { CanBePlaced = false };
		var placement = new WindowPlacement(frame);
		placement.Modes.ShouldBe([WindowMode.Windowed, WindowMode.Fullscreen]);

		placement.Open(WindowMode.Borderless, static () => { });
		placement.Mode.ShouldBe(WindowMode.Fullscreen);
		frame.HasScreen.ShouldBeTrue();
	}

	private sealed class PretendWindow(Rectangle<int> place) : IWindowFrame
	{
		private Rectangle<int> _ordinary = place;
		private bool _isRestoring;

		// As on Windows, before the call that moved it is over
		public event Action? Moved;

		public event Action? ScreensChanged;

		public bool CanBePlaced { get; init; } = true;

		/// <summary>Whether a maximized window is restored only as the next thing is done to it, as on X11.</summary>
		public bool RestoresLater { get; init; }

		public Rectangle<int> Place
		{
			get;
			private set
			{
				field = value;
				Moved?.Invoke();
			}
		} = place;

		public IReadOnlyList<Rectangle<int>> Screens { get; set; } = [Main, Beside];

		public bool IsMaximized { get; private set; }

		public bool HasBorder { get; private set; } = true;

		public bool HasScreen { get; private set; }

		/// <summary>How often it has been put anywhere.</summary>
		public int Moves { get; private set; }

		public void Maximize() => Maximize(Screens.First(screen => screen.Contains(Place.Origin)));

		public void Maximize(Rectangle<int> over)
		{
			Settle();
			(_ordinary, IsMaximized) = (Place, true);
			Place = over;
		}

		public void Restore()
		{
			_isRestoring = true;
			if (!RestoresLater)
				Settle();
		}

		/// <summary>Have the desktop get round to what it was asked for.</summary>
		public void Settle()
		{
			if (!_isRestoring)
				return;
			(_isRestoring, IsMaximized) = (false, false);
			Place = _ordinary;
		}

		public void SetBorder(bool hasBorder) => HasBorder = hasBorder;

		public void MoveTo(Rectangle<int> to) => Put(to, false);

		public void TakeScreen(int screen) => Put(Screens[screen], true);

		/// <summary>Plug screens in or out. A window that had one to itself is left an ordinary one in the corner, as GLFW leaves it.</summary>
		public void ChangeScreens(params Rectangle<int>[] screens)
		{
			Screens = screens;
			if (HasScreen)
				(HasScreen, Place) = (false, new Rectangle<int>(default, Place.Size));
			ScreensChanged?.Invoke();
		}

		private void Put(Rectangle<int> to, bool hasScreen)
		{
			Settle();
			(HasScreen, Moves) = (hasScreen, Moves + 1);
			Place = to;
		}
	}
}
