using System.Text;

using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Input;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>
/// What iOS's on-screen keyboard types, turned into the app's neutral input: typed and marked text become
/// <see cref="InputEventKind.Text"/> events, and the keyboard's deletions and its return key become Backspace and Enter
/// presses, which is how a text field already edits from a physical keyboard.
/// </summary>
/// <remarks>
/// <para>
/// The app owns the text, so this keeps none of what was typed. The keyboard sees a document that holds only the text it
/// is marking (composing): an input method for Chinese or Japanese marks what is typed until a conversion is picked, and
/// rewrites it as it goes. Marked text is sent to the app as it is typed, and each rewrite is sent as backspaces over the
/// part that changed followed by its new text, so the field always shows what the keyboard shows; committing it leaves it
/// there. With nothing marked the document is empty, with the caret in it.
/// </para>
/// <para>
/// A hardware keyboard types through here too. Its keys reach the app on their own (<see cref="IOSKeyboard"/>), so the
/// Backspace, Enter or Tab the text system makes of a key the app already has held is dropped: it is the same keystroke.
/// </para>
/// <para>
/// Positions are UTF-16 offsets into that document, as UIKit counts them. Runs on the main thread, which the app's frames
/// run on too, so it queues straight into the app.
/// </para>
/// </remarks>
internal sealed class IOSTextInput(IHostedApplication app, IOSKeyboard keyboard)
{
	/// <summary>
	/// Whether the app is taking frames, and so draining its input queue each one. While it is not, what is typed is
	/// dropped rather than left to fill the queue.
	/// </summary>
	public bool Accepting { get; set; }

	/// <summary>The text being marked, as the app has already been sent it: the whole of the keyboard's document.</summary>
	public string Marked { get; private set; } = "";

	/// <summary>Where the selection starts in <see cref="Marked"/>.</summary>
	public int SelectionStart { get; private set; }

	/// <summary>Where the selection ends in <see cref="Marked"/>: <see cref="SelectionStart"/> for a caret.</summary>
	public int SelectionEnd { get; private set; }

	/// <summary>
	/// Type <paramref name="text"/>, in place of any marked text: what the keyboard commits. A line break is Enter and a tab
	/// is Tab, pressed and released; other control characters are dropped.
	/// </summary>
	public void Insert(string text, long timestamp)
	{
		var common = Rewrite(text, timestamp);
		QueueTyped(text.AsSpan(common), timestamp);
		Clear();
	}

	/// <summary>Mark <paramref name="text"/>, in place of any marked text, with the selection the keyboard puts in it.</summary>
	public void SetMarked(string text, int selectionStart, int selectionLength, long timestamp)
	{
		var common = Rewrite(text, timestamp);
		QueueText(text.AsSpan(common), timestamp);
		Marked = text;
		Select(selectionStart, selectionStart + selectionLength);
	}

	/// <summary>Commit the marked text as it stands: the app already has it.</summary>
	public void Unmark() => Clear();

	/// <summary>Forget the marked text, for the keyboard going away or starting afresh: the app keeps what it was sent.</summary>
	public void Reset() => Clear();

	/// <summary>Replace part of the document. In an empty document that is typing <paramref name="text"/>.</summary>
	public void Replace(int start, int end, string text, long timestamp)
	{
		if (Marked.Length == 0)
		{
			QueueTyped(text, timestamp);
			return;
		}
		(start, end) = Order(Clamp(start), Clamp(end));
		var caret = start + text.Length;
		SetMarked(string.Concat(Marked.AsSpan(0, start), text, Marked.AsSpan(end)), caret, 0, timestamp);
	}

	/// <summary>
	/// Delete the selection, or the character before the caret: the keyboard's delete key. With nothing marked that is a
	/// Backspace pressed and released, deleting in the app's own text.
	/// </summary>
	public void DeleteBackward(long timestamp)
	{
		if (Marked.Length == 0)
		{
			Keystroke(Key.Backspace, timestamp);
			return;
		}
		var (start, end) = (SelectionStart, SelectionEnd);
		if (start == end)
		{
			if (start == 0)
			{
				// The character before the marked text is the app's: delete it from behind the marked text, then put that back.
				Backspace(Marked, timestamp);
				PressKey(Key.Backspace, timestamp);
				QueueText(Marked, timestamp);
				return;
			}
			start -= start >= 2 && char.IsSurrogatePair(Marked[start - 2], Marked[start - 1]) ? 2 : 1;
		}
		SetMarked(string.Concat(Marked.AsSpan(0, start), Marked.AsSpan(end)), start, 0, timestamp);
	}

	/// <summary>Move the selection within the document, clamped to it.</summary>
	public void Select(int start, int end) => (SelectionStart, SelectionEnd) = Order(Clamp(start), Clamp(end));

	/// <summary>Clamp an offset to the document.</summary>
	public int Clamp(int offset) => Math.Clamp(offset, 0, Marked.Length);

	private void Clear()
	{
		Marked = "";
		SelectionStart = SelectionEnd = 0;
	}

	// Turn the marked text the app was sent into the start of `text`: backspace over what differs from the end of the common
	// start. Returns the length of that common start, which the app already has.
	private int Rewrite(string text, long timestamp)
	{
		var common = 0;
		while (common < Marked.Length && common < text.Length && Marked[common] == text[common])
			common++;
		if (common > 0 && char.IsHighSurrogate(Marked[common - 1]))
			common--; // never split a pair: the app counts characters by code point
		Backspace(Marked.AsSpan(common), timestamp);
		return common;
	}

	private void Backspace(ReadOnlySpan<char> sent, long timestamp)
	{
		foreach (var _ in sent.EnumerateRunes())
			PressKey(Key.Backspace, timestamp);
	}

	// Text as typed: a line break (the return key's, or a hardware keyboard's) is Enter, and a tab is Tab.
	private void QueueTyped(ReadOnlySpan<char> text, long timestamp)
	{
		var lastWasReturn = false;
		foreach (var rune in text.EnumerateRunes())
		{
			switch (rune.Value)
			{
				case '\n' when lastWasReturn:
					break; // the second half of a CR LF
				case '\r' or '\n':
					Keystroke(Key.Enter, timestamp);
					break;
				case '\t':
					Keystroke(Key.Tab, timestamp);
					break;
				default:
					if (!Rune.IsControl(rune))
						QueueText(rune, timestamp);
					break;
			}
			lastWasReturn = rune.Value == '\r';
		}
	}

	private void QueueText(ReadOnlySpan<char> text, long timestamp)
	{
		foreach (var rune in text.EnumerateRunes())
			QueueText(rune, timestamp);
	}

	private void QueueText(Rune rune, long timestamp)
	{
		if (Accepting)
			app.QueueInput(InputEvent.Text((uint)rune.Value, timestamp));
	}

	// A key the keyboard pressed: unless it is a hardware key the app already has held, whose own down and up are this
	// keystroke. The keypad's Enter types a line break as Return does.
	private void Keystroke(Key key, long timestamp)
	{
		if (keyboard.IsHeld(key) || (key == Key.Enter && keyboard.IsHeld(Key.KeypadEnter)))
			return;
		PressKey(key, timestamp);
	}

	// A key pressed and released in the app's text, for an edit: always sent, whatever is held.
	private void PressKey(Key key, long timestamp)
	{
		if (!Accepting)
			return;
		app.QueueInput(InputEvent.KeyDown(key, timestamp));
		app.QueueInput(InputEvent.KeyUp(key, timestamp));
	}

	private static (int Start, int End) Order(int a, int b) => a <= b ? (a, b) : (b, a);
}
