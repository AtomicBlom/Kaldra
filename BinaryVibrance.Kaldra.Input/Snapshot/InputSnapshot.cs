using System.Numerics;

namespace BinaryVibrance.Kaldra.Input;

/// <summary>
/// The per-frame poll surface over preallocated buffers: which keys/buttons are held, where the pointer is, the
/// gamepads' state, and the active touches. A snapshot is <b>advanced</b> once per frame by an event stream
/// (<see cref="Advance"/>), which it folds into the state it holds, noting what went down and came up on the way
/// (<see cref="Pressed(Key)"/>/<see cref="Released(Key)"/>). Every input layer owns its own snapshot advanced by its own
/// surviving event stream; the bottom-of-stack snapshot is what the app polls.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Down(Key)"/> is the level as the frame ends, and <see cref="Pressed(Key)"/> and <see cref="Released(Key)"/>
/// are what happened within the frame, so no press is lost however slow the frame. A tap that begins and ends within one
/// frame is pressed and released, and not down; a button let go and pressed again within one is released and pressed, and
/// down. Where both are true, <see cref="Down(Key)"/> says which came last. So act on a press by
/// <see cref="Pressed(Key)"/>, not by <see cref="Down(Key)"/>, and whatever starts something on a press and stops it on a
/// release must look at both every frame. Several presses of one button within a frame are one.
/// </para>
/// <para>
/// The layer stack resolves a frame's input once, so a snapshot is valid for that whole frame — including every
/// fixed-step update within it. A <see cref="Pressed(Key)"/> edge is therefore visible to <i>all</i> fixed steps
/// of a frame; guard once-per-press logic accordingly rather than assuming one fixed step per edge.
/// </para>
/// </remarks>
public sealed class InputSnapshot
{
	// 256 key slots (four 64-bit words) — comfortably covers the dense Key enum with headroom.
	internal const int KeyWordCount = 4;
	internal const int PadSlots = 4;
	private const int AxesPerPad = 6;

	private readonly ulong[] _keys = new ulong[KeyWordCount];
	private readonly ulong[] _keysPressed = new ulong[KeyWordCount];
	private readonly ulong[] _keysReleased = new ulong[KeyWordCount];
	private uint _mouseButtons;
	private uint _mousePressed;
	private uint _mouseReleased;
	private Vector2 _pointer;
	private Vector2 _pointerPrev;
	private Vector2 _wheel;

	private readonly uint[] _padButtons = new uint[PadSlots];
	private readonly uint[] _padPressed = new uint[PadSlots];
	private readonly uint[] _padReleased = new uint[PadSlots];
	// Pad.Last's own, as which pad that is changes within a frame: what it holds, and what came up on it
	private uint _lastPadButtons;
	private uint _lastPadReleased;
	private readonly bool[] _padConnected = new bool[PadSlots];
	private readonly bool[] _padConnectedPrev = new bool[PadSlots];
	private readonly float[] _padAxes = new float[PadSlots * AxesPerPad];
	private readonly GamepadType[] _padType = new GamepadType[PadSlots];
	private readonly uint[] _padIds = new uint[PadSlots];   // vendor << 16 | product, as the connect event carried them

	private readonly TouchPoint[] _touches;
	private int _touchCount;

	private ButtonChange[] _changes = new ButtonChange[32];   // grows to the busiest frame's, and is kept
	private int _changeCount;

	private readonly RumbleQueue? _rumble;

	// How far a device must go to count as used (LastDevice): past a stick's drift, a resting finger on a trigger, a
	// nudged mouse
	private const float StickToUse = 0.4f, TriggerToUse = 0.3f, MouseMoveToUse = 8f;
	private Vector2? _moveAnchor;   // where the mouse lay when another device was last used

	/// <summary>Creates an empty snapshot. <paramref name="rumble"/> is the shared queue
	/// <see cref="Rumble"/> enqueues onto (null disables rumble output for this snapshot).</summary>
	public InputSnapshot(RumbleQueue? rumble = null, int maxTouches = 16)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(maxTouches, 1);
		_touches = new TouchPoint[maxTouches];
		_rumble = rumble;
	}

	/// <summary>The pointer position in surface pixels, as of this frame.</summary>
	public Vector2 PointerPosition => _pointer;

	/// <summary>How far the pointer moved since last frame.</summary>
	public Vector2 PointerDelta => _pointer - _pointerPrev;

	/// <summary>Accumulated scroll-wheel delta this frame (X horizontal, Y vertical).</summary>
	public Vector2 Wheel => _wheel;

	/// <summary>The active touch contacts this frame.</summary>
	public ReadOnlySpan<TouchPoint> Touches => _touches.AsSpan(0, _touchCount);

	/// <summary>Whether <paramref name="key"/> is held as the frame ends: false for a tap that ended within it.</summary>
	public bool Down(Key key) => (_keys[Word(key)] & Bit(key)) != 0;

	/// <summary>Whether <paramref name="key"/> went down at any point this frame, even if it came up again.</summary>
	public bool Pressed(Key key) => (_keysPressed[Word(key)] & Bit(key)) != 0;

	/// <summary>Whether <paramref name="key"/> came up at any point this frame, even if it went down again.</summary>
	public bool Released(Key key) => (_keysReleased[Word(key)] & Bit(key)) != 0;

	/// <summary>Whether <paramref name="button"/> is held as the frame ends: false for a click that ended within it.</summary>
	public bool Down(MouseButton button) => (_mouseButtons & Bit(button)) != 0;

	/// <summary>Whether <paramref name="button"/> went down at any point this frame, even if it came up again.</summary>
	public bool Pressed(MouseButton button) => (_mousePressed & Bit(button)) != 0;

	/// <summary>Whether <paramref name="button"/> came up at any point this frame, even if it went down again.</summary>
	public bool Released(MouseButton button) => (_mouseReleased & Bit(button)) != 0;

	/// <summary>Whether <paramref name="button"/> is held on the pad last used (<see cref="Pad.Last"/>).</summary>
	public bool Down(GamepadButton button) => Gamepad(Pad.Last).Down(button);

	/// <summary>Whether <paramref name="button"/> was pressed this frame on the pad last used, which pressing it makes it.</summary>
	public bool Pressed(GamepadButton button) => Gamepad(Pad.Last).Pressed(button);

	/// <summary>Whether <paramref name="button"/> was released this frame on the pad last used.</summary>
	public bool Released(GamepadButton button) => Gamepad(Pad.Last).Released(button);

	/// <summary>
	/// The device the player last used: <see cref="InputDevice.Keyboard"/>, <see cref="InputDevice.Mouse"/>,
	/// <see cref="InputDevice.Gamepad"/> (which one in <see cref="LastPad"/>) or <see cref="InputDevice.Touch"/>;
	/// <see cref="InputDevice.None"/> until something is. Moved by a key or button going down, the wheel, a mouse moved
	/// more than a few pixels, a touch, a stick pushed past 0.4 or a trigger past 0.3 — not by a stick's drift. For
	/// prompts that follow what the player has in hand.
	/// </summary>
	public InputDevice LastDevice { get; private set; }

	/// <summary>The gamepad last used (0..3), or -1 if none has been since it connected.</summary>
	public int LastPad { get; private set; } = -1;

	/// <summary>
	/// A by-value view of gamepad <paramref name="index"/> (0..3), or of the pad last used for <see cref="Pad.Last"/>
	/// (the first connected one before any is used); a disconnected default for out-of-range. For <see cref="Pad.Last"/> its
	/// presses and releases are those of whichever pad was last used as each came, so a pad taking over, or being unplugged,
	/// later in the frame hides none.
	/// </summary>
	public GamepadState Gamepad(int index)
	{
		var pressed = 0u;
		var released = 0u;
		if (index == Pad.Last)
		{
			index = LastPadSlot;
			released = _lastPadReleased;
			foreach (var pad in _padPressed)
				pressed |= pad;   // pressing a button makes its pad the last used
		}
		else if ((uint)index < PadSlots)
		{
			pressed = _padPressed[index];
			released = _padReleased[index];
		}
		else
			return default;

		var axisBase = index * AxesPerPad;
		return new GamepadState(
			_padConnected[index], _padConnectedPrev[index],
			_padButtons[index], pressed, released,
			_padAxes[axisBase + (int)GamepadAxis.LeftX],
			_padAxes[axisBase + (int)GamepadAxis.LeftY],
			_padAxes[axisBase + (int)GamepadAxis.RightX],
			_padAxes[axisBase + (int)GamepadAxis.RightY],
			_padAxes[axisBase + (int)GamepadAxis.LeftTrigger],
			_padAxes[axisBase + (int)GamepadAxis.RightTrigger],
			_padType[index], _padIds[index]);
	}

	/// <summary>Enqueues a rumble effect for a gamepad (a no-op if this snapshot has no rumble queue).</summary>
	public void Rumble(int padIndex, float lowFrequency, float highFrequency, float seconds)
		=> _rumble?.Enqueue(new RumbleCommand(padIndex, lowFrequency, highFrequency, seconds));

	/// <summary>
	/// Advances the snapshot one frame: resets what is per frame (presses and releases, wheel, pointer delta baseline,
	/// hotplug/touch lifecycle), then folds <paramref name="events"/> into the current state.
	/// </summary>
	public void Advance(ReadOnlySpan<InputEvent> events)
	{
		BeginFrame();
		foreach (ref readonly var e in events)
		{
			Apply(in e);
			if (e.Device == InputDevice.Gamepad)
				FollowLastPad();
		}
	}

	private void BeginFrame()
	{
		Frame++;
		Array.Clear(_keysPressed);
		Array.Clear(_keysReleased);
		_mousePressed = 0;
		_mouseReleased = 0;
		Array.Clear(_padPressed);
		Array.Clear(_padReleased);
		_lastPadReleased = 0;
		_changeCount = 0;
		_pointerPrev = _pointer;
		_wheel = Vector2.Zero;
		Array.Copy(_padConnected, _padConnectedPrev, PadSlots);

		// Drop contacts that ended or were cancelled last frame; the live ones stand still until an event says otherwise.
		var live = 0;
		for (var i = 0; i < _touchCount; i++)
		{
			var t = _touches[i];
			if (t.Gone)
				continue;
			_touches[live++] = t with { Phase = TouchPhase.Stationary, Previous = t.Position, BeganThisFrame = false };
		}

		_touchCount = live;
	}

	private void Apply(in InputEvent e)
	{
		switch (e.Kind)
		{
			case InputEventKind.KeyDown:
				SetKey(e.Key, down: true);
				Used(InputDevice.Keyboard);
				break;
			case InputEventKind.KeyUp:
				SetKey(e.Key, down: false);
				break;
			case InputEventKind.MouseButtonDown:
				SetMouseButton(e.Button, down: true);
				Used(InputDevice.Mouse);
				break;
			case InputEventKind.MouseButtonUp:
				SetMouseButton(e.Button, down: false);
				break;
			case InputEventKind.PointerMove:
				_pointer = new Vector2(e.X, e.Y);
				if (e.PointerType == PointerDeviceType.Mouse && LastDevice != InputDevice.Mouse)
				{
					// A mouse moved far enough from where it lay when something else was last used; not a nudged desk
					_moveAnchor ??= _pointer;
					if (Vector2.Distance(_pointer, _moveAnchor.Value) > MouseMoveToUse)
						Used(InputDevice.Mouse);
				}
				break;
			case InputEventKind.PointerPlace:
				// Here, and still: whatever this frame's moves before it were, it hasn't moved
				_pointer = _pointerPrev = new Vector2(e.X, e.Y);
				break;
			case InputEventKind.Wheel:
				_wheel += new Vector2(e.X, e.Y);
				Used(InputDevice.Mouse);
				break;
			case InputEventKind.GamepadButtonDown:
				if ((uint)e.PadIndex < PadSlots)
				{
					SetPadButton(e.PadIndex, e.GamepadButton, down: true);
					Used(InputDevice.Gamepad, e.PadIndex);
				}
				break;
			case InputEventKind.GamepadButtonUp:
				if ((uint)e.PadIndex < PadSlots)
					SetPadButton(e.PadIndex, e.GamepadButton, down: false);
				break;
			case InputEventKind.GamepadAxis:
				if ((uint)e.PadIndex < PadSlots && (uint)e.Code < AxesPerPad)
				{
					_padAxes[(e.PadIndex * AxesPerPad) + e.Code] = e.Value;
					// Past drift: a stick well off centre, a trigger squeezed
					bool trigger = e.Code >= (int)GamepadAxis.LeftTrigger;
					if (MathF.Abs(e.Value) > (trigger ? TriggerToUse : StickToUse))
						Used(InputDevice.Gamepad, e.PadIndex);
				}
				break;
			case InputEventKind.GamepadConnected:
				if ((uint)e.PadIndex < PadSlots)
				{
					_padConnected[e.PadIndex] = true;
					_padType[e.PadIndex] = (GamepadType)e.Code;
					_padIds[e.PadIndex] = e.CodePoint;
					ClearPad(e.PadIndex);
				}

				break;
			case InputEventKind.GamepadDisconnected:
				if ((uint)e.PadIndex < PadSlots)
				{
					_padConnected[e.PadIndex] = false;
					_padType[e.PadIndex] = GamepadType.Unknown;
					_padIds[e.PadIndex] = 0;
					ClearPad(e.PadIndex);
					if (LastPad == e.PadIndex)
						LastPad = -1;   // the next pad used takes over; until then Pad.Last reads the first connected
				}

				break;
			case InputEventKind.Touch:
				ApplyTouch(in e);
				Used(InputDevice.Touch);
				break;
			case InputEventKind.Text:
			case InputEventKind.None:
			default:
				// Text carries no polled level state; it is observed only as an event.
				break;
		}
	}

	private void ApplyTouch(in InputEvent e)
	{
		var at = new Vector2(e.X, e.Y);
		for (var i = 0; i < _touchCount; i++)
		{
			ref var t = ref _touches[i];
			if (t.Id != e.PointerId || t.Gone)
				continue;
			// A contact that came down this frame stays Began through its moves, so the frame still sees it begin;
			// lifting it is reported whatever, with BeganThisFrame kept
			var phase = e.Phase switch
			{
				TouchPhase.Moved or TouchPhase.Stationary when t.BeganThisFrame => TouchPhase.Began,
				TouchPhase.Stationary when at != t.Previous => TouchPhase.Moved,
				var p => p,
			};
			t = t with { Position = at, Phase = phase };
			return;
		}

		// A contact the snapshot hasn't seen: one coming down, or one whose down it missed (taken as coming down now). An
		// up for a contact it never saw holds nothing, so it is dropped
		if (e.Phase is TouchPhase.Ended or TouchPhase.Canceled)
			return;
		if (_touchCount < _touches.Length)
			_touches[_touchCount++] = new TouchPoint(e.PointerId, at, TouchPhase.Began, at, at, BeganThisFrame: true);
	}

	// A (dis)connecting pad holds nothing, so let go of its buttons and centre its axes. On disconnect this turns a button
	// held at unplug into a clean release this frame rather than stranding it: GamepadState.Down reports the mask without
	// consulting Connected, so a button left held would read held forever. On connect it discards any stale state left by a
	// prior pad at the same index.
	private void ClearPad(int index)
	{
		for (var held = _padButtons[index]; held != 0; held &= held - 1)
			SetPadButton(index, (GamepadButton)BitOperations.TrailingZeroCount(held), down: false);
		var axisBase = index * AxesPerPad;
		for (var a = 0; a < AxesPerPad; a++)
			_padAxes[axisBase + a] = 0f;
	}

	private void Used(InputDevice device, int pad = -1)
	{
		if (device != InputDevice.Mouse)
			_moveAnchor = null;
		LastDevice = device;
		if (device == InputDevice.Gamepad)
			LastPad = pad;
	}

	internal ulong KeyWordAt(int word) => _keys[word];

	internal uint MouseButtonBits => _mouseButtons;

	internal uint PadButtonBits(int pad) => _padButtons[pad];

	internal ulong KeysPressedAt(int word) => _keysPressed[word];

	internal uint MousePressedBits => _mousePressed;

	internal uint PadPressedBits(int pad) => _padPressed[pad];

	// Counts the frames advanced, so that what looks at a snapshot twice can tell whether it is still the same frame's
	internal long Frame { get; private set; }

	// Every button that went down or up this frame, in order
	internal ReadOnlySpan<ButtonChange> Changes => _changes.AsSpan(0, _changeCount);

	// The pad Pad.Last reads: the one last used, or the first connected before any is
	private int LastPadSlot => LastPad >= 0 ? LastPad : Math.Max(0, Array.IndexOf(_padConnected, true));

	private void SetKey(Key key, bool down)
	{
		var w = Word(key);
		if (Set(ref _keys[w], ref _keysPressed[w], ref _keysReleased[w], Bit(key), down))
			AddChange(new ButtonChange(InputFamily.Keyboard, -1, (int)key, down));
	}

	private void SetMouseButton(MouseButton button, bool down)
	{
		if (Set(ref _mouseButtons, ref _mousePressed, ref _mouseReleased, Bit(button), down))
			AddChange(new ButtonChange(InputFamily.Mouse, -1, (int)button, down));
	}

	private void SetPadButton(int pad, GamepadButton button, bool down)
	{
		var bit = 1u << (int)button;
		if (!Set(ref _padButtons[pad], ref _padPressed[pad], ref _padReleased[pad], bit, down))
			return;
		AddChange(new ButtonChange(InputFamily.Gamepad, pad, (int)button, down));
		if (!down && pad == LastPadSlot)
			_lastPadReleased |= bit;
	}

	// Pad.Last's changes, after an event that may have moved a button or changed which pad it is: a button both pads hold
	// stays down as one takes over from the other. Downs come first, so that an action bound to a button of each does too
	private void FollowLastPad()
	{
		var held = _padButtons[LastPadSlot];
		for (var down = held & ~_lastPadButtons; down != 0; down &= down - 1)
			AddChange(new ButtonChange(InputFamily.Gamepad, Pad.Last, BitOperations.TrailingZeroCount(down), Down: true));
		for (var up = _lastPadButtons & ~held; up != 0; up &= up - 1)
			AddChange(new ButtonChange(InputFamily.Gamepad, Pad.Last, BitOperations.TrailingZeroCount(up), Down: false));
		_lastPadButtons = held;
	}

	// Puts a button down or up. False, and no edge, where it already was: a key repeating, or an up whose down a layer above
	// kept to itself
	private static bool Set<T>(ref T held, ref T pressed, ref T released, T bit, bool down) where T : IBinaryInteger<T>
	{
		if ((held & bit) != T.Zero == down)
			return false;
		held ^= bit;
		if (down)
			pressed |= bit;
		else
			released |= bit;
		return true;
	}

	private void AddChange(ButtonChange change)
	{
		if (_changeCount == _changes.Length)
			Array.Resize(ref _changes, _changes.Length * 2);
		_changes[_changeCount++] = change;
	}

	private static int Word(Key key) => (int)key >> 6;

	private static ulong Bit(Key key) => 1UL << ((int)key & 63);

	private static uint Bit(MouseButton button) => 1u << (int)button;
}
