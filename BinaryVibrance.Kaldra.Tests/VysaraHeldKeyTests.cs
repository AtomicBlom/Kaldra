using System.Numerics;

using BinaryVibrance.Kaldra.Input;
using BinaryVibrance.Kaldra.UI.Vysara;

using BinaryVibrance.Vysara;
using BinaryVibrance.Vysara.Controls;
using BinaryVibrance.Vysara.RoutedEvents;

using VirtualKey = BinaryVibrance.Vysara.Input.VirtualKey;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// A keyboard key held down through <see cref="VysaraInputLayer"/>, sent once as every host sends it: in a text box the
/// keys that delete and move the caret repeat, timed by the frames, and nothing else does.
/// </summary>
public class VysaraHeldKeyTests
{
	private static readonly Vector2 Surface = new(400f, 300f);

	// Two text boxes and a button in a row, the first box focused, and every key press that reaches any of them
	private sealed class Page
	{
		private double _now;

		public UIHost Host { get; } = new();
		public TextBox First { get; } = new() { Width = 100f, Text = "0123456789" };
		public TextBox Second { get; } = new() { Width = 100f, Text = "0123456789" };
		public Button Button { get; } = new() { Width = 80f, Height = 30f };
		public VysaraInputLayer Layer { get; }
		public InputLayerStack Stack { get; } = new();
		public List<(VirtualKey Key, bool Repeat, double At)> Presses { get; } = [];

		public Page()
		{
			var row = new StackPanel { Orientation = Orientation.Horizontal };
			row.Children.Add(First);
			row.Children.Add(Second);
			row.Children.Add(Button);
			row.PreviewKeyDown += (_, e) =>
			{
				var key = (KeyRoutedEventArgs)e;
				Presses.Add((key.Key, key.KeyStatusRepeat, _now));
			};
			Host.CreateRoot(UILayer.Default).Root.Content = row;
			Host.Tick(0.016, 0f, Surface);
			Layer = new VysaraInputLayer(Host);
			Stack.Push(Layer);
			Focus(First);
		}

		public void Focus(UIElement element) => Host.Focus.TrySetFocus(element, FocusState.Programmatic).ShouldBeTrue();

		public void Frame(double deltaSeconds, params InputEvent[] events)
		{
			Stack.Resolve(events, deltaSeconds);
			Host.Tick(deltaSeconds, 0f, Surface);
		}

		// The frames after the one a key went down in
		public void Hold(int frames, int framesPerSecond)
		{
			for (var frame = 1; frame <= frames; frame++)
			{
				_now = (double)frame / framesPerSecond;
				Frame(1.0 / framesPerSecond);
			}
		}
	}

	[Test]
	[Arguments(Key.Backspace, 60)]
	[Arguments(Key.Backspace, 120)]
	[Arguments(Key.Delete, 60)]
	[Arguments(Key.Left, 60)]
	[Arguments(Key.Right, 60)]
	public void A_key_held_in_a_text_box_repeats_by_the_frame_time(Key key, int framesPerSecond)
	{
		var page = new Page();

		page.Frame(1.0 / framesPerSecond, InputEvent.KeyDown(key));
		page.Hold(framesPerSecond / 2, framesPerSecond);

		// 0.4 s is 24 frames of 1/60 s, and 1/30 s is two
		page.Presses.Select(press => press.At).ShouldBe([0.0, 24 / 60.0, 26 / 60.0, 28 / 60.0, 30 / 60.0]);
		page.Presses.Select(press => press.Repeat).ShouldBe([false, true, true, true, true]);
	}

	[Test]
	public void A_held_Backspace_goes_on_deleting_and_a_held_arrow_goes_on_moving_the_caret()
	{
		var page = new Page();

		page.Frame(0.0, InputEvent.KeyDown(Key.Backspace));
		page.Hold(frames: 28, framesPerSecond: 60);
		page.Frame(0.0, InputEvent.KeyUp(Key.Backspace));
		page.First.Text.ShouldBe("012345");

		page.Frame(0.0, InputEvent.KeyDown(Key.Left));
		page.Hold(frames: 24, framesPerSecond: 60);
		page.First.SelectionStart.ShouldBe(4);

		// Shift, pressed with the arrow still held, selects from there on
		page.Frame(0.0, InputEvent.KeyDown(Key.LeftShift));
		page.Hold(frames: 4, framesPerSecond: 60);
		page.First.SelectionStart.ShouldBe(2);
		page.First.SelectionLength.ShouldBe(2);
	}

	[Test]
	public void A_long_frame_repeats_a_held_key_once_and_a_frame_of_no_time_not_at_all()
	{
		var page = new Page();
		page.Frame(10.0, InputEvent.KeyDown(Key.Backspace));   // the long frame was over before the press
		page.Presses.Count.ShouldBe(1);

		page.Frame(10.0);
		page.Presses.Count.ShouldBe(2);
		page.Frame(0.0);
		page.Presses.Count.ShouldBe(2);
	}

	[Test]
	public void Letting_go_of_a_key_or_pressing_another_ends_its_repeat()
	{
		(string What, InputEvent Event)[] ends =
		[
			("let go", InputEvent.KeyUp(Key.Backspace)),
			("a letter", InputEvent.KeyDown(Key.A)),
			("a key Vysara has no name for", InputEvent.KeyDown(Key.Comma)),
			("text from a key with no Key", InputEvent.Text('<')),
		];
		foreach (var (what, end) in ends)
		{
			var page = new Page();
			page.Frame(0.0, InputEvent.KeyDown(Key.Backspace));
			page.Frame(0.4);
			page.Presses.Count(press => press.Key == VirtualKey.Back).ShouldBe(2, what);

			page.Frame(0.0, end);
			page.Frame(1.0);
			page.Frame(1.0);

			page.Presses.Count(press => press.Key == VirtualKey.Back).ShouldBe(2, what);
		}
	}

	[Test]
	public void The_key_pressed_last_is_the_one_that_repeats()
	{
		var page = new Page();
		page.Frame(0.0, InputEvent.KeyDown(Key.Left));
		page.Frame(0.3);

		page.Frame(0.0, InputEvent.KeyDown(Key.Backspace));
		page.Frame(0.3);
		page.Presses.Count.ShouldBe(2);   // its own whole wait, whatever the first had left
		page.Frame(0.1);
		page.Presses[^1].ShouldBe((VirtualKey.Back, true, 0.0));
		page.Presses.Count.ShouldBe(3);

		page.Frame(0.0, InputEvent.KeyUp(Key.Backspace));
		page.Frame(1.0);
		page.Presses.Count.ShouldBe(3);   // the first, still held, doesn't take over again
	}

	[Test]
	public void A_held_letter_types_as_often_as_the_host_sends_its_text()
	{
		var page = new Page();
		page.First.Text = "";

		page.Frame(0.0, InputEvent.KeyDown(Key.A), InputEvent.Text('a'));
		page.Hold(frames: 60, framesPerSecond: 60);
		page.First.Text.ShouldBe("a");
		page.Frame(1.0 / 60, InputEvent.Text('a'));
		page.First.Text.ShouldBe("aa");

		page.Presses.Count.ShouldBe(1);
	}

	[Test]
	[Arguments(Key.Enter)]
	[Arguments(Key.KeypadEnter)]
	[Arguments(Key.Escape)]
	[Arguments(Key.Space)]
	[Arguments(Key.Up)]
	[Arguments(Key.Down)]
	[Arguments(Key.PageDown)]
	[Arguments(Key.Home)]
	public void A_key_that_acts_once_or_isnt_the_text_box_s_doesnt_repeat(Key key)
	{
		var page = new Page();

		page.Frame(0.0, InputEvent.KeyDown(key));
		page.Hold(frames: 60, framesPerSecond: 60);

		page.Presses.Count.ShouldBe(1);
	}

	[Test]
	public void A_held_Tab_moves_focus_once()
	{
		var page = new Page();

		page.Frame(0.0, InputEvent.KeyDown(Key.Tab));
		page.Hold(frames: 60, framesPerSecond: 60);

		page.Host.Focus.FocusedElement.ShouldBe(page.Second);
	}

	[Test]
	[Arguments(Key.Backspace)]
	[Arguments(Key.Delete)]
	[Arguments(Key.Left)]
	[Arguments(Key.Right)]
	public void Nothing_repeats_with_another_control_focused(Key key)
	{
		var page = new Page();
		page.Focus(page.Button);

		page.Frame(0.0, InputEvent.KeyDown(key));
		page.Hold(frames: 60, framesPerSecond: 60);

		page.Presses.Count.ShouldBe(1);
	}

	[Test]
	public void A_key_repeats_only_in_the_text_box_it_was_pressed_in()
	{
		var page = new Page();
		page.Focus(page.Button);
		page.Frame(0.0, InputEvent.KeyDown(Key.Backspace));

		page.Focus(page.First);   // held as the box takes focus: not a press in it
		page.Frame(1.0);
		page.First.Text.ShouldBe("0123456789");

		page.Frame(0.0, InputEvent.KeyUp(Key.Backspace), InputEvent.KeyDown(Key.Backspace));
		page.First.Text.ShouldBe("012345678");
		page.Focus(page.Second);
		page.Frame(1.0);
		page.Second.Text.ShouldBe("0123456789");

		page.Focus(page.First);   // back again, and it has been let go of
		page.Frame(1.0);
		page.First.Text.ShouldBe("012345678");
	}

	[Test]
	public void With_the_pad_taken_a_held_arrow_is_the_d_pad_s_alone_and_Backspace_still_repeats()
	{
		var page = new Page();
		page.Layer.PadNavigation = true;

		page.Frame(0.0, InputEvent.KeyDown(Key.Backspace));
		page.Frame(0.4);
		page.First.Text.ShouldBe("01234567");

		page.Frame(0.0, InputEvent.KeyDown(Key.Left));   // nothing that way, so the box keeps focus
		page.Frame(0.4);
		page.Frame(0.0625);
		page.Host.Focus.FocusedElement.ShouldBe(page.First);
		page.First.Text.ShouldBe("01234567");
		page.Presses.ShouldNotContain(press => press.Key == VirtualKey.Left);
		page.Presses.Count(press => press.Key == VirtualKey.GamepadDPadLeft).ShouldBe(2);   // the d-pad's rate, not a text box's
	}

	[Test]
	public void A_key_held_as_the_UI_takes_the_pad_doesnt_repeat()
	{
		var page = new Page();
		page.Frame(0.0, InputEvent.KeyDown(Key.Left));

		page.Layer.PadNavigation = true;
		page.Frame(1.0);

		page.Presses.Count.ShouldBe(1);
	}

	[Test]
	public void A_key_let_go_while_the_layer_was_off_the_stack_doesnt_repeat_when_it_is_back()
	{
		var page = new Page();
		page.Frame(0.0, InputEvent.KeyDown(Key.Backspace));

		page.Stack.Remove(page.Layer).ShouldBeTrue();
		page.Frame(0.0, InputEvent.KeyUp(Key.Backspace));
		page.Stack.Push(page.Layer);
		page.Frame(1.0);

		page.Presses.Count.ShouldBe(1);
	}

	[Test]
	public void Holding_a_key_in_a_text_box_in_a_stack_resolved_without_a_time_throws()
	{
		var page = new Page();
		page.Stack.Resolve([InputEvent.KeyDown(Key.Backspace)]);

		Should.Throw<InvalidOperationException>(() => page.Stack.Resolve([]));
	}
}
