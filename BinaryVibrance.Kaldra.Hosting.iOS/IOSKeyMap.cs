using BinaryVibrance.Kaldra.Input;

using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>
/// The iOS → neutral key table: a hardware keyboard's HID usage (<see cref="UIKey.KeyCode"/>) to a <see cref="Key"/>. The
/// iOS counterpart to the Android host's keycode table and the desktop pump's Silk table. Usages name physical keys, so
/// typed characters ride the separate text channel.
/// </summary>
internal static class IOSKeyMap
{
	/// <summary>The neutral key for a HID usage, or <see cref="Key.Unknown"/> for one with no equivalent.</summary>
	public static Key ToKey(UIKeyboardHidUsage usage) => usage switch
	{
		>= UIKeyboardHidUsage.KeyboardA and <= UIKeyboardHidUsage.KeyboardZ => Key.A + (int)(usage - UIKeyboardHidUsage.KeyboardA),
		// The number row runs 1 to 9, then 0.
		>= UIKeyboardHidUsage.Keyboard1 and <= UIKeyboardHidUsage.Keyboard9 => Key.Digit1 + (int)(usage - UIKeyboardHidUsage.Keyboard1),
		UIKeyboardHidUsage.Keyboard0 => Key.Digit0,
		>= UIKeyboardHidUsage.KeyboardF1 and <= UIKeyboardHidUsage.KeyboardF12 => Key.F1 + (int)(usage - UIKeyboardHidUsage.KeyboardF1),
		>= UIKeyboardHidUsage.KeyboardF13 and <= UIKeyboardHidUsage.KeyboardF24 => Key.F13 + (int)(usage - UIKeyboardHidUsage.KeyboardF13),
		>= UIKeyboardHidUsage.Keypad1 and <= UIKeyboardHidUsage.Keypad9 => Key.Keypad1 + (int)(usage - UIKeyboardHidUsage.Keypad1),
		UIKeyboardHidUsage.Keypad0 => Key.Keypad0,

		UIKeyboardHidUsage.KeyboardSpacebar => Key.Space,
		UIKeyboardHidUsage.KeyboardReturnOrEnter => Key.Enter,
		UIKeyboardHidUsage.KeyboardEscape => Key.Escape,
		UIKeyboardHidUsage.KeyboardTab => Key.Tab,
		UIKeyboardHidUsage.KeyboardDeleteOrBackspace => Key.Backspace,
		UIKeyboardHidUsage.KeyboardDeleteForward => Key.Delete,
		UIKeyboardHidUsage.KeyboardInsert => Key.Insert,
		UIKeyboardHidUsage.KeyboardHome => Key.Home,
		UIKeyboardHidUsage.KeyboardEnd => Key.End,
		UIKeyboardHidUsage.KeyboardPageUp => Key.PageUp,
		UIKeyboardHidUsage.KeyboardPageDown => Key.PageDown,

		UIKeyboardHidUsage.KeyboardLeftArrow => Key.Left,
		UIKeyboardHidUsage.KeyboardRightArrow => Key.Right,
		UIKeyboardHidUsage.KeyboardUpArrow => Key.Up,
		UIKeyboardHidUsage.KeyboardDownArrow => Key.Down,

		UIKeyboardHidUsage.KeyboardLeftShift => Key.LeftShift,
		UIKeyboardHidUsage.KeyboardRightShift => Key.RightShift,
		UIKeyboardHidUsage.KeyboardLeftControl => Key.LeftControl,
		UIKeyboardHidUsage.KeyboardRightControl => Key.RightControl,
		UIKeyboardHidUsage.KeyboardLeftAlt => Key.LeftAlt, // Option
		UIKeyboardHidUsage.KeyboardRightAlt => Key.RightAlt,
		UIKeyboardHidUsage.KeyboardLeftGui => Key.LeftSuper, // Command
		UIKeyboardHidUsage.KeyboardRightGui => Key.RightSuper,
		UIKeyboardHidUsage.KeyboardApplication or UIKeyboardHidUsage.KeyboardMenu => Key.Menu,

		UIKeyboardHidUsage.KeyboardCapsLock => Key.CapsLock,
		UIKeyboardHidUsage.KeypadNumLock => Key.NumLock,
		UIKeyboardHidUsage.KeyboardScrollLock => Key.ScrollLock,
		UIKeyboardHidUsage.KeyboardPrintScreen => Key.PrintScreen,
		UIKeyboardHidUsage.KeyboardPause => Key.Pause,

		UIKeyboardHidUsage.KeyboardHyphen => Key.Minus,
		UIKeyboardHidUsage.KeyboardEqualSign => Key.Equal,
		UIKeyboardHidUsage.KeyboardOpenBracket => Key.LeftBracket,
		UIKeyboardHidUsage.KeyboardCloseBracket => Key.RightBracket,
		// An ISO keyboard's # key sits where a US keyboard's backslash does, as the desktop host reads it.
		UIKeyboardHidUsage.KeyboardBackslash or UIKeyboardHidUsage.KeyboardNonUSPound => Key.Backslash,
		UIKeyboardHidUsage.KeyboardSemicolon => Key.Semicolon,
		UIKeyboardHidUsage.KeyboardQuote => Key.Apostrophe,
		UIKeyboardHidUsage.KeyboardGraveAccentAndTilde => Key.Grave,
		UIKeyboardHidUsage.KeyboardComma => Key.Comma,
		UIKeyboardHidUsage.KeyboardPeriod => Key.Period,
		UIKeyboardHidUsage.KeyboardSlash => Key.Slash,

		UIKeyboardHidUsage.KeypadSlash => Key.KeypadDivide,
		UIKeyboardHidUsage.KeypadAsterisk => Key.KeypadMultiply,
		UIKeyboardHidUsage.KeypadHyphen => Key.KeypadSubtract,
		UIKeyboardHidUsage.KeypadPlus => Key.KeypadAdd,
		UIKeyboardHidUsage.KeypadPeriod => Key.KeypadDecimal,
		UIKeyboardHidUsage.KeypadEnter => Key.KeypadEnter,
		UIKeyboardHidUsage.KeypadEqualSign or UIKeyboardHidUsage.KeypadEqualSignAS400 => Key.KeypadEqual,

		_ => Key.Unknown,
	};
}
