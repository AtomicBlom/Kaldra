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

		public bool CanBePlaced { get; init; } = true;

		public Rectangle<int> Place { get; private set; } = place;

		public IReadOnlyList<Rectangle<int>> Screens { get; set; } = [Main, Beside];

		public bool IsMaximized { get; private set; }

		public bool HasBorder { get; private set; } = true;

		public bool HasScreen { get; private set; }

		/// <summary>How often it has been put anywhere.</summary>
		public int Moves { get; private set; }

		public void Maximize()
		{
			(_ordinary, IsMaximized) = (Place, true);
			Place = Screens[0];
		}

		public void Restore() => (Place, IsMaximized) = (_ordinary, false);

		public void SetBorder(bool hasBorder) => HasBorder = hasBorder;

		public void MoveTo(Rectangle<int> to) => (Place, HasScreen, Moves) = (to, false, Moves + 1);

		public void TakeScreen(int screen) => (Place, HasScreen, Moves) = (Screens[screen], true, Moves + 1);
	}
}
