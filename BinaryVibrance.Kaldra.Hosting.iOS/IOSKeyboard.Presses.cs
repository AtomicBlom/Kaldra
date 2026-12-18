using BinaryVibrance.Kaldra.Input;

using Foundation;
using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

// UIKit's presses, read as keys. A press reaches the first responder: the view while a text field takes text, the view
// controller otherwise.
internal sealed partial class IOSKeyboard
{
	/// <summary>
	/// Send the keys in <paramref name="presses"/> going down. With <paramref name="typeCharacters"/>, also send what they
	/// type: for when no text input takes it, the text system typing it otherwise. With <paramref name="composing"/> an input
	/// method is composing text and the keys are its own, as a desktop input method's are: only modifiers reach the app.
	/// Returns whether any press was a keyboard key the app knows.
	/// </summary>
	public bool Began(NSSet<UIPress> presses, bool typeCharacters, bool composing)
	{
		var known = false;
		foreach (var press in presses)
		{
			if (press.Key is not { } uiKey)
				continue;
			var key = IOSKeyMap.ToKey(uiKey.KeyCode);
			known |= key != Key.Unknown;
			if (composing && !IsModifier(key))
				continue;
			// Command and Control make a key a shortcut, which types nothing, as on the desktop.
			var shortcut = (uiKey.ModifierFlags & (UIKeyModifierFlags.Command | UIKeyModifierFlags.Control)) != 0;
			var text = typeCharacters && !shortcut && Types(key) ? uiKey.Characters : null;
			Press(key, text, Milliseconds(press.Timestamp));
		}
		return known;
	}

	/// <summary>Send the keys in <paramref name="presses"/> going up: let go, or taken away by the system.</summary>
	public void Ended(NSSet<UIPress> presses)
	{
		foreach (var press in presses)
		{
			if (press.Key is { } uiKey)
				Release(IOSKeyMap.ToKey(uiKey.KeyCode), Milliseconds(press.Timestamp));
		}
	}

	// UIKit stamps presses as it stamps touches: seconds since the device started.
	private static long Milliseconds(double seconds) => (long)(seconds * 1000);
}
