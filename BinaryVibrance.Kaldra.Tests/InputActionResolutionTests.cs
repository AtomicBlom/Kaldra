using System.Numerics;
using BinaryVibrance.Kaldra.Input;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>Action resolution against a snapshot: button edges (including the multi-source no-refire rule), scalar
/// axes with deadzone, and vector actions from the WASD composite and a gamepad stick.</summary>
public class InputActionResolutionTests
{
	[Test]
	public void Button_action_reports_edges_across_frames()
	{
		var actions = InputActions.Define(b => b.Button("jump", Key.Space, Pad.South));
		var jump = actions.Button("jump");
		var snap = new InputSnapshot();

		snap.Advance([InputEvent.KeyDown(Key.Space)]);
		actions.Resolve(snap);
		actions.Down(jump).ShouldBeTrue();
		actions.Pressed(jump).ShouldBeTrue();

		snap.Advance([]);
		actions.Resolve(snap);
		actions.Down(jump).ShouldBeTrue();
		actions.Pressed(jump).ShouldBeFalse();

		snap.Advance([InputEvent.KeyUp(Key.Space)]);
		actions.Resolve(snap);
		actions.Down(jump).ShouldBeFalse();
		actions.Released(jump).ShouldBeTrue();
	}

	[Test]
	public void Button_action_does_not_refire_when_a_second_source_engages()
	{
		var actions = InputActions.Define(b => b.Button("fire", Key.Space, Pad.South));
		var fire = actions.Button("fire");
		var snap = new InputSnapshot();

		snap.Advance([InputEvent.GamepadConnected(0), InputEvent.KeyDown(Key.Space)]);
		actions.Resolve(snap);
		actions.Pressed(fire).ShouldBeTrue();

		// A different bound source engaging while the action is already held is not a new press.
		snap.Advance([InputEvent.GamepadButtonDown(0, GamepadButton.South)]);
		actions.Resolve(snap);
		actions.Down(fire).ShouldBeTrue();
		actions.Pressed(fire).ShouldBeFalse();
	}

	[Test]
	public void Axis_action_from_a_key_pair_reads_minus_one_to_one()
	{
		var actions = InputActions.Define(b => b.Axis("throttle", Composite.Axis(Key.S, Key.W)));
		var throttle = actions.Axis("throttle");
		var snap = new InputSnapshot();

		snap.Advance([InputEvent.KeyDown(Key.W)]);
		actions.Resolve(snap);
		actions.Value(throttle).ShouldBe(1f, 0.0001);

		snap.Advance([InputEvent.KeyUp(Key.W), InputEvent.KeyDown(Key.S)]);
		actions.Resolve(snap);
		actions.Value(throttle).ShouldBe(-1f, 0.0001);
	}

	[Test]
	public void Axis_action_applies_its_deadzone_to_an_analog_source()
	{
		var actions = InputActions.Define(b => b.Axis("aim", GamepadAxis.RightX).Deadzone(Deadzone.Radial(0.2f)));
		var aim = actions.Axis("aim");
		var snap = new InputSnapshot();

		snap.Advance([InputEvent.GamepadConnected(0), InputEvent.GamepadAxisMoved(0, GamepadAxis.RightX, 0.1f)]);
		actions.Resolve(snap);
		actions.Value(aim).ShouldBe(0f, 0.0001);

		snap.Advance([InputEvent.GamepadAxisMoved(0, GamepadAxis.RightX, 0.6f)]);
		actions.Resolve(snap);
		actions.Value(aim).ShouldBe(0.5f, 0.0001); // (0.6-0.2)/0.8
	}

	[Test]
	public void Vector_action_resolves_the_wasd_composite()
	{
		var actions = InputActions.Define(b => b.Vector("move", Composite.Wasd));
		var move = actions.Vector("move");
		var snap = new InputSnapshot();

		snap.Advance([InputEvent.KeyDown(Key.D)]);
		actions.Resolve(snap);
		actions.Value(move).ShouldBe(new Vector2(1f, 0f));

		// D + W → (right, up) = (1, 1), clamped to unit length but keeping the diagonal.
		snap.Advance([InputEvent.KeyDown(Key.W)]);
		actions.Resolve(snap);
		var diagonal = actions.Value(move);
		diagonal.Length().ShouldBe(1f, 0.0001);
		(diagonal.X > 0f).ShouldBeTrue();
		(diagonal.Y > 0f).ShouldBeTrue();
	}

	[Test]
	public void Vector_action_deadzones_a_gamepad_stick()
	{
		var actions = InputActions.Define(b => b.Vector("move", Pad.LeftStick).Deadzone(Deadzone.Radial(0.2f)));
		var move = actions.Vector("move");
		var snap = new InputSnapshot();

		snap.Advance(
		[
			InputEvent.GamepadConnected(0),
			InputEvent.GamepadAxisMoved(0, GamepadAxis.LeftX, 0.1f),
			InputEvent.GamepadAxisMoved(0, GamepadAxis.LeftY, 0f),
		]);
		actions.Resolve(snap);
		actions.Value(move).ShouldBe(Vector2.Zero); // stick drift inside the deadzone

		snap.Advance([InputEvent.GamepadAxisMoved(0, GamepadAxis.LeftX, 1f)]);
		actions.Resolve(snap);
		actions.Value(move).X.ShouldBe(1f, 0.0001);
	}

	[Test]
	public void A_button_action_sees_a_tap_within_one_frame()
	{
		var (actions, jump, snap) = Jump();

		Frame(actions, snap, InputEvent.KeyDown(Key.Space), InputEvent.KeyUp(Key.Space));
		Edges(actions, jump).ShouldBe((true, true, false));

		Frame(actions, snap);
		Edges(actions, jump).ShouldBe((false, false, false));
	}

	[Test]
	public void A_button_action_sees_a_release_and_re_press_within_one_frame()
	{
		var (actions, jump, snap) = Jump();
		Frame(actions, snap, InputEvent.GamepadConnected(0), InputEvent.GamepadButtonDown(0, GamepadButton.South));

		Frame(actions, snap, InputEvent.GamepadButtonUp(0, GamepadButton.South), InputEvent.GamepadButtonDown(0, GamepadButton.South));
		Edges(actions, jump).ShouldBe((true, true, true));

		Frame(actions, snap);
		Edges(actions, jump).ShouldBe((false, false, true));
	}

	[Test]
	public void A_second_source_tapped_while_the_first_is_held_is_no_edge()
	{
		var (actions, jump, snap) = Jump();
		Frame(actions, snap, InputEvent.GamepadConnected(0), InputEvent.KeyDown(Key.Space));

		Frame(actions, snap, InputEvent.GamepadButtonDown(0, GamepadButton.South), InputEvent.GamepadButtonUp(0, GamepadButton.South));
		Edges(actions, jump).ShouldBe((false, false, true));

		// Nor is the first let go and pressed again while the second holds the action
		Frame(actions, snap, InputEvent.GamepadButtonDown(0, GamepadButton.South));
		Frame(actions, snap, InputEvent.KeyUp(Key.Space), InputEvent.KeyDown(Key.Space));
		Edges(actions, jump).ShouldBe((false, false, true));
	}

	[Test]
	public void Changing_sources_within_one_frame_is_a_press_only_if_the_first_was_let_go_before()
	{
		var (actions, jump, snap) = Jump();
		Frame(actions, snap, InputEvent.GamepadConnected(0), InputEvent.KeyDown(Key.Space));

		// The pad's button goes down before the key comes up: held throughout
		Frame(actions, snap, InputEvent.GamepadButtonDown(0, GamepadButton.South), InputEvent.KeyUp(Key.Space));
		Edges(actions, jump).ShouldBe((false, false, true));

		// The pad's comes up before the key goes down: let go, and pressed again
		Frame(actions, snap, InputEvent.GamepadButtonUp(0, GamepadButton.South), InputEvent.KeyDown(Key.Space));
		Edges(actions, jump).ShouldBe((true, true, true));
	}

	[Test]
	public void A_control_tapped_as_a_press_from_outside_lapses_is_pressed_anew()
	{
		var (actions, jump, snap) = Jump();
		actions.Press(jump);
		Frame(actions, snap);
		Edges(actions, jump).ShouldBe((true, false, true));

		Frame(actions, snap, InputEvent.KeyDown(Key.Space));
		Edges(actions, jump).ShouldBe((true, true, true));
	}

	[Test]
	public void A_control_tapped_during_a_press_from_outside_is_the_one_press()
	{
		var (actions, jump, snap) = Jump();
		actions.Press(jump);
		Frame(actions, snap, InputEvent.KeyDown(Key.Space), InputEvent.KeyUp(Key.Space));
		Edges(actions, jump).ShouldBe((true, false, true));

		Frame(actions, snap);
		Edges(actions, jump).ShouldBe((false, true, false));
	}

	[Test]
	public void A_pad_reconnecting_within_a_frame_lets_go_of_what_it_held()
	{
		var (actions, jump, snap) = Jump();
		Frame(actions, snap, InputEvent.GamepadConnected(0), InputEvent.GamepadButtonDown(0, GamepadButton.South));

		Frame(actions, snap, InputEvent.GamepadDisconnected(0), InputEvent.GamepadConnected(0));
		Edges(actions, jump).ShouldBe((false, true, false));

		Frame(actions, snap, InputEvent.GamepadButtonDown(0, GamepadButton.South));
		Edges(actions, jump).ShouldBe((true, false, true));
	}

	[Test]
	public void Rebinding_to_a_control_let_go_this_frame_reports_no_release_without_a_press()
	{
		var (actions, jump, snap) = Jump();
		Frame(actions, snap, InputEvent.KeyDown(Key.Enter));
		actions.Rebind("jump", Key.Enter);

		Frame(actions, snap, InputEvent.KeyUp(Key.Enter));
		Edges(actions, jump).ShouldBe((false, false, false));
	}

	[Test]
	public void A_tap_on_the_pad_in_use_is_kept_when_another_pad_takes_over_in_the_same_frame()
	{
		var (actions, jump, snap) = Jump();
		Frame(actions, snap, InputEvent.GamepadConnected(0), InputEvent.GamepadConnected(1));

		Frame(actions, snap,
			InputEvent.GamepadButtonDown(0, GamepadButton.South), InputEvent.GamepadButtonUp(0, GamepadButton.South),
			InputEvent.GamepadAxisMoved(1, GamepadAxis.LeftX, 0.9f));

		Edges(actions, jump).ShouldBe((true, true, false));
		(snap.Pressed(GamepadButton.South), snap.Released(GamepadButton.South), snap.Down(GamepadButton.South)).ShouldBe((true, true, false));
	}

	[Test]
	[Arguments(0, 1)]
	[Arguments(1, 0)]
	public void A_press_on_a_pad_unplugged_in_the_same_frame_is_kept_whatever_its_slot(int unplugged, int other)
	{
		var (actions, jump, snap) = Jump();
		Frame(actions, snap, InputEvent.GamepadConnected(unplugged), InputEvent.GamepadConnected(other));

		Frame(actions, snap, InputEvent.GamepadButtonDown(unplugged, GamepadButton.South), InputEvent.GamepadDisconnected(unplugged));

		Edges(actions, jump).ShouldBe((true, true, false));
		(snap.Pressed(GamepadButton.South), snap.Released(GamepadButton.South), snap.Down(GamepadButton.South)).ShouldBe((true, true, false));
	}

	[Test]
	public void A_second_pad_pressing_what_the_first_holds_is_no_edge_for_the_action()
	{
		var (actions, jump, snap) = Jump();
		Frame(actions, snap, InputEvent.GamepadConnected(0), InputEvent.GamepadConnected(1), InputEvent.GamepadButtonDown(0, GamepadButton.South));

		Frame(actions, snap, InputEvent.GamepadButtonDown(1, GamepadButton.South));
		Edges(actions, jump).ShouldBe((false, false, true));
		snap.Pressed(GamepadButton.South).ShouldBeTrue();   // though the button did go down

		// Nor is the second unplugged while the first still holds it
		Frame(actions, snap, InputEvent.GamepadDisconnected(1));
		Edges(actions, jump).ShouldBe((false, false, true));
	}

	[Test]
	public void The_pad_in_use_changing_lets_go_of_what_the_first_held()
	{
		var (actions, jump, snap) = Jump();
		Frame(actions, snap, InputEvent.GamepadConnected(0), InputEvent.GamepadConnected(1), InputEvent.GamepadButtonDown(0, GamepadButton.South));

		Frame(actions, snap, InputEvent.GamepadAxisMoved(1, GamepadAxis.LeftX, 0.9f));
		Edges(actions, jump).ShouldBe((false, true, false));
	}

	[Test]
	public void A_control_bound_twice_and_to_a_pad_of_its_own_still_gives_one_edge_at_a_time()
	{
		var actions = InputActions.Define(b => b.Button("jump", Key.Space, Key.Space, Pad.South, Pad.OnPad(Pad.South, 0)));
		var jump = actions.Button("jump");
		var snap = new InputSnapshot();

		Frame(actions, snap, InputEvent.GamepadConnected(0), InputEvent.KeyDown(Key.Space));
		Edges(actions, jump).ShouldBe((true, false, true));
		Frame(actions, snap, InputEvent.GamepadButtonDown(0, GamepadButton.South), InputEvent.KeyUp(Key.Space));
		Edges(actions, jump).ShouldBe((false, false, true));
		Frame(actions, snap, InputEvent.GamepadButtonUp(0, GamepadButton.South));
		Edges(actions, jump).ShouldBe((false, true, false));
	}

	[Test]
	public void A_tap_is_seen_at_the_end_of_a_very_busy_frame()
	{
		var (actions, jump, snap) = Jump();
		var events = new List<InputEvent>();
		for (var i = 0; i < 100; i++)
			events.AddRange([InputEvent.KeyDown(Key.A), InputEvent.KeyUp(Key.A)]);
		events.AddRange([InputEvent.KeyDown(Key.Space), InputEvent.KeyUp(Key.Space)]);

		Frame(actions, snap, [.. events]);
		Edges(actions, jump).ShouldBe((true, true, false));
	}

	[Test]
	public void A_composite_reads_what_is_held_as_the_frame_ends()
	{
		var actions = InputActions.Define(b => b.Vector("move", Composite.Wasd));
		var move = actions.Vector("move");
		var snap = new InputSnapshot();

		Frame(actions, snap, InputEvent.KeyDown(Key.D), InputEvent.KeyUp(Key.D));
		actions.Value(move).ShouldBe(Vector2.Zero);

		Frame(actions, snap, InputEvent.KeyDown(Key.D));
		Frame(actions, snap, InputEvent.KeyUp(Key.D), InputEvent.KeyDown(Key.D));
		actions.Value(move).ShouldBe(new Vector2(1f, 0f));
	}

	[Test]
	public void Rebinding_captures_a_tap_within_one_frame_but_not_the_one_that_started_it()
	{
		var snap = new InputSnapshot();
		snap.Advance([InputEvent.KeyDown(Key.Enter), InputEvent.KeyUp(Key.Enter)]);
		var capture = new BindingCapture(InputDevice.Keyboard | InputDevice.Mouse | InputDevice.Gamepad, snap);
		capture.Poll(snap).ShouldBe(CaptureState.Waiting);

		snap.Advance([InputEvent.KeyDown(Key.J), InputEvent.KeyUp(Key.J)]);
		capture.Poll(snap).ShouldBe(CaptureState.Captured);
		capture.Captured.ShouldBe(InputControl.Of(Key.J));

		capture = new BindingCapture(InputDevice.Mouse, snap);
		snap.Advance([InputEvent.MouseButtonDown(MouseButton.Right), InputEvent.MouseButtonUp(MouseButton.Right)]);
		capture.Poll(snap).ShouldBe(CaptureState.Captured);
		capture.Captured.ShouldBe(InputControl.Of(MouseButton.Right));

		capture = new BindingCapture(InputDevice.Gamepad, snap);
		snap.Advance([InputEvent.GamepadConnected(1), InputEvent.GamepadButtonDown(1, GamepadButton.West), InputEvent.GamepadButtonUp(1, GamepadButton.West)]);
		capture.Poll(snap).ShouldBe(CaptureState.Captured);
		capture.Captured.ShouldBe(InputControl.Of(GamepadButton.West));
	}

#if !DEBUG
	[Test]
	public void Resolving_taps_every_frame_allocates_nothing()
	{
		var (actions, jump, snap) = Jump();
		var events = new[] { InputEvent.KeyDown(Key.Space), InputEvent.KeyUp(Key.Space), InputEvent.KeyDown(Key.Space), InputEvent.KeyUp(Key.Space) };
		for (var i = 0; i < 200; i++)
			Frame(actions, snap, events);

		Allocations.ShouldAllocateNothing(() =>
		{
			for (var i = 0; i < 1000; i++)
				Frame(actions, snap, events);
		});
		actions.Pressed(jump).ShouldBeTrue();
	}
#endif

	private static (InputActions Actions, ButtonAction Jump, InputSnapshot Snapshot) Jump()
	{
		var actions = InputActions.Define(b => b.Button("jump", Key.Space, Pad.South));
		return (actions, actions.Button("jump"), new InputSnapshot());
	}

	private static void Frame(InputActions actions, InputSnapshot snapshot, params ReadOnlySpan<InputEvent> events)
	{
		snapshot.Advance(events);
		actions.Resolve(snapshot);
	}

	private static (bool Pressed, bool Released, bool Down) Edges(InputActions actions, ButtonAction action)
		=> (actions.Pressed(action), actions.Released(action), actions.Down(action));
}
