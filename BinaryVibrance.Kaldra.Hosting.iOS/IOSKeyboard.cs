using System.Globalization;
using System.Text;

using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Input;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>
/// A hardware keyboard, turned into the app's neutral input as the desktop and Android hosts send it: each key goes down
/// once when pressed and up when let go, and what it types arrives on the separate text channel.
/// </summary>
/// <remarks>
/// <para>
/// A held key does not send its down again; text repeats instead, as UIKit's text system repeats it. Modifiers are keys like
/// any other, so the app knows Shift, Control, Option (Alt) and Command (Super) from what is held. Runs on the main thread,
/// which the app's frames run on too, so it queues straight into the app.
/// </para>
/// <para>
/// While a text field takes text, the text system types what the keys type, and the on-screen keyboard's own edits arrive as
/// key presses too (<see cref="IOSTextInput"/>); those for a key already held here are the same keystroke, and
/// <see cref="IsHeld"/> lets the text input drop them.
/// </para>
/// </remarks>
internal sealed partial class IOSKeyboard(IHostedApplication app)
{
	// What the app has been sent as held, by neutral key.
	private readonly bool[] _held = new bool[256];

	/// <summary>
	/// Whether the app is taking frames, and so draining its input queue each one. While it is not, new presses are dropped
	/// rather than left to fill the queue; letting go of a key already held still sends its up.
	/// </summary>
	public bool Accepting { get; set; }

	/// <summary>Whether the app has been sent <paramref name="key"/> going down and not yet up.</summary>
	public bool IsHeld(Key key) => _held[(int)key];

	/// <summary>
	/// Send <paramref name="key"/> going down, then <paramref name="text"/>, what it types. A key with no neutral equivalent
	/// only types; one already held sends nothing, being the same press again.
	/// </summary>
	public void Press(Key key, ReadOnlySpan<char> text, long timestamp)
	{
		if (!Accepting)
			return;
		if (key != Key.Unknown)
		{
			if (_held[(int)key])
				return;
			_held[(int)key] = true;
			app.QueueInput(InputEvent.KeyDown(key, timestamp));
		}
		foreach (var rune in text.EnumerateRunes())
		{
			// Control characters are keys (Return, Tab, Escape); private-use ones are how Apple names function keys.
			if (!Rune.IsControl(rune) && Rune.GetUnicodeCategory(rune) != UnicodeCategory.PrivateUse)
				app.QueueInput(InputEvent.Text((uint)rune.Value, timestamp));
		}
	}

	/// <summary>Send <paramref name="key"/> going up, if the app has it held.</summary>
	public void Release(Key key, long timestamp)
	{
		if (key == Key.Unknown || !_held[(int)key])
			return;
		_held[(int)key] = false;
		app.QueueInput(InputEvent.KeyUp(key, timestamp));
	}

	/// <summary>
	/// Let go of every key held, for the app losing the user's attention or the screen, after which their ups never come.
	/// </summary>
	public void ReleaseAll(long timestamp)
	{
		for (var i = 0; i < _held.Length; i++)
		{
			if (_held[i])
				Release((Key)i, timestamp);
		}
	}

	/// <summary>Whether <paramref name="key"/> is a modifier, whose state the app needs even while an input method has the keys.</summary>
	public static bool IsModifier(Key key) => key is >= Key.LeftShift and <= Key.RightSuper or Key.CapsLock;

	/// <summary>
	/// Whether what <paramref name="key"/> produces is text: a letter, digit, space, punctuation or a keypad character, or a key
	/// with no neutral equivalent (one of a national layout's own). Return, Tab, the arrows and the like are keys only.
	/// </summary>
	public static bool Types(Key key) => key is Key.Unknown
		or >= Key.A and <= Key.Space
		or >= Key.Minus and <= Key.Slash
		or >= Key.Keypad0 and <= Key.KeypadDecimal
		or Key.KeypadEqual;
}
