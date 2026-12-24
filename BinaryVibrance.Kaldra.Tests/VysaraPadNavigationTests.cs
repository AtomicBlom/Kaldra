using System.Numerics;

using BinaryVibrance.Kaldra.Input;
using BinaryVibrance.Kaldra.UI.Vysara;

using BinaryVibrance.Vysara;
using BinaryVibrance.Vysara.Controls;
using BinaryVibrance.Vysara.RoutedEvents;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// A pad through Vysara (<see cref="VysaraInputLayer.PadNavigation"/>): the d-pad and the left stick move focus by
/// position, South presses the focused button, and the pad goes no further down the stack while the UI has it.
/// </summary>
public class VysaraPadNavigationTests
{
	private static readonly Vector2 Surface = new(400f, 300f);

	private static (UIHost Host, InputLayerStack Stack, VysaraInputLayer Layer, Button Left, Button Right) Page()
	{
		var host = new UIHost();
		var view = host.CreateRoot(UILayer.Default);
		var panel = new StackPanel { Orientation = Orientation.Horizontal };
		var left = new Button { Width = 80f, Height = 30f };
		var right = new Button { Width = 80f, Height = 30f };
		panel.Children.Add(left);
		panel.Children.Add(right);
		view.Root.Content = panel;
		host.Tick(0.016, 0f, Surface);
		var stack = new InputLayerStack();
		var layer = new VysaraInputLayer(host);
		stack.Push(layer);
		return (host, stack, layer, left, right);
	}

	private static InputSnapshot Frame(UIHost host, InputLayerStack stack, params InputEvent[] events)
		=> Frame(host, stack, 0.016, events);

	private static InputSnapshot Frame(UIHost host, InputLayerStack stack, double deltaSeconds, params InputEvent[] events)
	{
		var output = stack.Resolve(events, deltaSeconds);
		host.Tick(deltaSeconds, 0f, Surface);
		return output;
	}

	[Test]
	public void The_dpad_and_stick_move_focus_and_South_presses()
	{
		var (host, stack, layer, left, right) = Page();
		int clicks = 0;
		right.Click += (_, _) => clicks++;
		layer.PadNavigation = true;
		Frame(host, stack, InputEvent.GamepadConnected(0));

		Frame(host, stack, InputEvent.GamepadButtonDown(0, GamepadButton.DPadRight), InputEvent.GamepadButtonUp(0, GamepadButton.DPadRight));
		host.Focus.FocusedElement.ShouldBe(left);   // nothing focused: the first
		Frame(host, stack, InputEvent.GamepadAxisMoved(0, GamepadAxis.LeftX, 0.9f));
		host.Focus.FocusedElement.ShouldBe(right);
		Frame(host, stack, InputEvent.GamepadAxisMoved(0, GamepadAxis.LeftX, 0.8f));
		host.Focus.FocusedElement.ShouldBe(right);   // still held: no second move until it repeats

		Frame(host, stack, InputEvent.GamepadButtonDown(0, GamepadButton.South), InputEvent.GamepadButtonUp(0, GamepadButton.South));
		clicks.ShouldBe(1);
	}

	[Test]
	public void The_pad_reaches_the_game_only_while_the_UI_doesnt_have_it()
	{
		var (host, stack, layer, _, _) = Page();
		Frame(host, stack, InputEvent.GamepadConnected(0));

		layer.PadNavigation = true;
		Frame(host, stack, InputEvent.GamepadButtonDown(0, GamepadButton.South)).Gamepad(0).Down(GamepadButton.South).ShouldBeFalse();
		Frame(host, stack, InputEvent.GamepadButtonUp(0, GamepadButton.South));

		layer.PadNavigation = false;
		Frame(host, stack, InputEvent.GamepadButtonDown(0, GamepadButton.South)).Gamepad(0).Down(GamepadButton.South).ShouldBeTrue();
	}

	// Holds a direction for a second of frames at this rate, and gives when each of its key presses reached the focused button
	private static List<double> PressTimes(int framesPerSecond, InputEvent held)
	{
		var (host, stack, layer, left, _) = Page();
		layer.PadNavigation = true;
		host.Focus.TrySetFocus(left, FocusState.Programmatic).ShouldBeTrue();
		var now = 0.0;
		var presses = new List<double>();
		left.KeyDown += (_, e) =>
		{
			((KeyRoutedEventArgs)e).KeyStatusRepeat.ShouldBe(presses.Count > 0);
			e.Handled = true;   // or it moves the focus away
			presses.Add(now);
		};

		Frame(host, stack, 1.0 / framesPerSecond, held);
		for (var frame = 1; frame <= framesPerSecond; frame++)
		{
			now = (double)frame / framesPerSecond;
			Frame(host, stack, 1.0 / framesPerSecond);
		}
		return presses;
	}

	[Test]
	[Arguments(64)]
	[Arguments(128)]
	public void A_held_direction_repeats_by_the_frame_time_whatever_holds_it(int framesPerSecond)
	{
		// The first frame at or after 0.4 s, then after each further 0.09 s: the same frames at both rates
		double[] expected = [0.0, 0.40625, 0.5, 0.59375, 0.6875, 0.78125, 0.875, 0.96875];

		PressTimes(framesPerSecond, InputEvent.GamepadButtonDown(0, GamepadButton.DPadRight)).ShouldBe(expected);
		PressTimes(framesPerSecond, InputEvent.GamepadAxisMoved(0, GamepadAxis.LeftX, 0.9f)).ShouldBe(expected);
		PressTimes(framesPerSecond, InputEvent.KeyDown(Key.Right)).ShouldBe(expected);
	}

	[Test]
	public void At_60_frames_a_second_the_repeats_land_on_their_frames_despite_rounding()
	{
		// 0.4 s is 24 frames exactly, which 1/60 added up falls short of; 0.09 s is 5.4, so every sixth
		int[] frames = [0, 24, 30, 36, 42, 48, 54, 60];

		PressTimes(60, InputEvent.GamepadButtonDown(0, GamepadButton.DPadRight)).ShouldBe(frames.Select(frame => frame / 60.0));
	}

	[Test]
	public void A_long_frame_repeats_a_held_direction_once_and_a_frame_of_no_time_not_at_all()
	{
		var (host, stack, layer, left, _) = Page();
		layer.PadNavigation = true;
		host.Focus.TrySetFocus(left, FocusState.Programmatic).ShouldBeTrue();
		var presses = 0;
		left.KeyDown += (_, e) =>
		{
			e.Handled = true;
			presses++;
		};
		Frame(host, stack, InputEvent.GamepadButtonDown(0, GamepadButton.DPadRight));

		Frame(host, stack, 10.0);
		presses.ShouldBe(2);
		Frame(host, stack, 0.0);
		presses.ShouldBe(2);
		Frame(host, stack, 0.0625);   // no backlog from the long frame: the whole wait again
		presses.ShouldBe(2);
	}

	[Test]
	public void A_direction_held_as_the_UI_lets_go_of_the_pad_and_takes_it_back_doesnt_repeat()
	{
		var (host, stack, layer, left, right) = Page();
		layer.PadNavigation = true;
		host.Focus.TrySetFocus(left, FocusState.Programmatic).ShouldBeTrue();
		Frame(host, stack, InputEvent.GamepadButtonDown(0, GamepadButton.DPadRight));
		host.Focus.FocusedElement.ShouldBe(right);

		layer.PadNavigation = false;
		layer.PadNavigation = true;
		host.Focus.TrySetFocus(left, FocusState.Programmatic).ShouldBeTrue();
		Frame(host, stack, 1.0);

		host.Focus.FocusedElement.ShouldBe(left);
	}

	[Test]
	public void Holding_a_direction_in_a_stack_resolved_without_a_time_throws()
	{
		var (_, stack, layer, _, _) = Page();
		layer.PadNavigation = true;
		stack.Resolve([InputEvent.GamepadButtonDown(0, GamepadButton.DPadRight)]);

		Should.Throw<InvalidOperationException>(() => stack.Resolve([]));
	}

	[Test]
	public void A_direction_waits_its_whole_time_from_each_press()
	{
		var (host, stack, layer, left, _) = Page();
		layer.PadNavigation = true;
		host.Focus.TrySetFocus(left, FocusState.Programmatic).ShouldBeTrue();
		var presses = 0;
		left.KeyDown += (_, e) =>
		{
			e.Handled = true;
			presses++;
		};
		var down = InputEvent.GamepadButtonDown(0, GamepadButton.DPadRight);
		var up = InputEvent.GamepadButtonUp(0, GamepadButton.DPadRight);

		Frame(host, stack, 1.0, down);   // the long frame was over before the press
		presses.ShouldBe(1);
		Frame(host, stack, 0.375);
		presses.ShouldBe(1);

		Frame(host, stack, 0.0, up, down);   // let go and pressed again: the 0.375 s don't count
		presses.ShouldBe(2);
		Frame(host, stack, 0.375);
		presses.ShouldBe(2);
		Frame(host, stack, 0.125);
		presses.ShouldBe(3);

		Frame(host, stack, 0.0, up);
		Frame(host, stack, 1.0);
		presses.ShouldBe(3);
	}
}
