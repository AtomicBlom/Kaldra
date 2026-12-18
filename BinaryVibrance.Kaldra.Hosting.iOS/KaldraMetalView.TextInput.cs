using System.Runtime.Versioning;

using CoreGraphics;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

// The view as UIKit's text input: what the keyboard types goes to the app through IOSTextInput. It is UITextInput rather
// than the simpler UIKeyInput so that marked text (an input method for Chinese or Japanese composing a word) reaches the
// app as it is typed, as Android's composing text does; UIKeyInput only hears what is committed.
//
// The app owns the text and lays it out, so the keyboard's document is only the text being marked (see IOSTextInput), and
// the view knows nothing of where the app draws its field: the geometry calls answer with the view's top-left corner.
internal sealed partial class KaldraMetalView : IUITextInput
{
	private UITextInputStringTokenizer? _tokenizer;

	// Plain text with no suggestions, corrections or rewriting, which would change text the app already holds and which
	// this side cannot see, and a Done key that is Enter: the traits of the Android host's EditorInfo.
	[Export("autocapitalizationType")]
	public UITextAutocapitalizationType AutocapitalizationType { get; set; } = UITextAutocapitalizationType.None;

	[Export("autocorrectionType")]
	public UITextAutocorrectionType AutocorrectionType { get; set; } = UITextAutocorrectionType.No;

	[Export("spellCheckingType")]
	public UITextSpellCheckingType SpellCheckingType { get; set; } = UITextSpellCheckingType.No;

	[Export("smartQuotesType", ArgumentSemantic.Assign)]
	public UITextSmartQuotesType SmartQuotesType { get; set; } = UITextSmartQuotesType.No;

	[Export("smartDashesType", ArgumentSemantic.Assign)]
	public UITextSmartDashesType SmartDashesType { get; set; } = UITextSmartDashesType.No;

	[Export("smartInsertDeleteType", ArgumentSemantic.Assign)]
	public UITextSmartInsertDeleteType SmartInsertDeleteType { get; set; } = UITextSmartInsertDeleteType.No;

	[Export("keyboardType")]
	public UIKeyboardType KeyboardType { get; set; } = UIKeyboardType.Default;

	[Export("returnKeyType")]
	public UIReturnKeyType ReturnKeyType { get; set; } = UIReturnKeyType.Done;

	[SupportedOSPlatform("ios17.0")]
	[Export("inlinePredictionType", ArgumentSemantic.Assign)]
	public UITextInlinePredictionType InlinePredictionType { get; set; } = UITextInlinePredictionType.No;

	[SupportedOSPlatform("ios18.0")]
	[Export("mathExpressionCompletionType")]
	public UITextMathExpressionCompletionType MathExpressionCompletionType { get; set; } = UITextMathExpressionCompletionType.No;

	[SupportedOSPlatform("ios18.0")]
	[Export("writingToolsBehavior")]
	public UIWritingToolsBehavior WritingToolsBehavior { get; set; } = UIWritingToolsBehavior.None;

	// The app may well hold text the keyboard cannot see, so its delete key always has something to delete.
	[Export("hasText")]
	public bool HasText => true;

	[Export("insertText:")]
	public void InsertText(string text) => _text.Insert(text ?? "", Now());

	[Export("deleteBackward")]
	public void DeleteBackward() => _text.DeleteBackward(Now());

	[Export("selectedTextRange")]
	public UITextRange? SelectedTextRange
	{
		get => new KaldraTextRange(_text.SelectionStart, _text.SelectionEnd);
		set
		{
			if (value is KaldraTextRange range)
				_text.Select(range.StartOffset, range.EndOffset);
		}
	}

	// UIKit reads nil as nothing marked; the binding says it is never null.
	[Export("markedTextRange")]
	public UITextRange MarkedTextRange => _text.Marked.Length == 0 ? null! : new KaldraTextRange(0, _text.Marked.Length);

	[Export("markedTextStyle", ArgumentSemantic.Copy)]
	public NSDictionary? MarkedTextStyle { get; set; }

	[Export("beginningOfDocument")]
	public UITextPosition BeginningOfDocument => new KaldraTextPosition(0);

	[Export("endOfDocument")]
	public UITextPosition EndOfDocument => new KaldraTextPosition(_text.Marked.Length);

	[Export("inputDelegate", ArgumentSemantic.Assign)]
	public NSObject? WeakInputDelegate { get; set; }

	[Export("tokenizer")]
	public NSObject WeakTokenizer => _tokenizer ??= new UITextInputStringTokenizer(this);

	[Export("textInRange:")]
	public string TextInRange(UITextRange range)
	{
		var (start, end) = Offsets(range);
		return _text.Marked[start..end];
	}

	[Export("replaceRange:withText:")]
	public void ReplaceText(UITextRange range, string text)
	{
		var (start, end) = Offsets(range);
		_text.Replace(start, end, text ?? "", Now());
	}

	[Export("setMarkedText:selectedRange:")]
	public void SetMarkedText(string markedText, NSRange selectedRange)
	{
		var start = selectedRange.Location is >= 0 and <= int.MaxValue ? (int)selectedRange.Location : 0;
		var length = selectedRange.Length is >= 0 and <= int.MaxValue ? (int)selectedRange.Length : 0;
		_text.SetMarked(markedText ?? "", start, length, Now());
	}

	[Export("unmarkText")]
	public void UnmarkText() => _text.Unmark();

	[Export("textRangeFromPosition:toPosition:")]
	public UITextRange GetTextRange(UITextPosition fromPosition, UITextPosition toPosition) =>
		new KaldraTextRange(Offset(fromPosition), Offset(toPosition));

	// Null past either end of the document, as UIKit asks.
	[Export("positionFromPosition:offset:")]
	public UITextPosition GetPosition(UITextPosition fromPosition, nint offset)
	{
		var to = Offset(fromPosition) + offset;
		return to < 0 || to > _text.Marked.Length ? null! : new KaldraTextPosition((int)to);
	}

	// One line of text, laid out left to right: up and left are back, down and right are on.
	[Export("positionFromPosition:inDirection:offset:")]
	public UITextPosition GetPosition(UITextPosition fromPosition, UITextLayoutDirection inDirection, nint offset) =>
		GetPosition(fromPosition, inDirection is UITextLayoutDirection.Left or UITextLayoutDirection.Up ? -offset : offset);

	[Export("comparePosition:toPosition:")]
	public NSComparisonResult ComparePosition(UITextPosition first, UITextPosition second) =>
		Offset(first).CompareTo(Offset(second)) switch
		{
			< 0 => NSComparisonResult.Ascending,
			> 0 => NSComparisonResult.Descending,
			_ => NSComparisonResult.Same,
		};

	[Export("offsetFromPosition:toPosition:")]
	public nint GetOffsetFromPosition(UITextPosition fromPosition, UITextPosition toPosition) =>
		Offset(toPosition) - Offset(fromPosition);

	[Export("positionWithinRange:farthestInDirection:")]
	public UITextPosition GetPositionWithinRange(UITextRange range, UITextLayoutDirection direction)
	{
		var (start, end) = Offsets(range);
		return new KaldraTextPosition(direction is UITextLayoutDirection.Left or UITextLayoutDirection.Up ? start : end);
	}

	[Export("characterRangeByExtendingPosition:inDirection:")]
	public UITextRange GetCharacterRange(UITextPosition byExtendingPosition, UITextLayoutDirection direction)
	{
		var at = Offset(byExtendingPosition);
		return direction is UITextLayoutDirection.Left or UITextLayoutDirection.Up
			? new KaldraTextRange(0, at)
			: new KaldraTextRange(at, _text.Marked.Length);
	}

	[Export("baseWritingDirectionForPosition:inDirection:")]
	public NSWritingDirection GetBaseWritingDirection(UITextPosition forPosition, UITextStorageDirection direction) =>
		NSWritingDirection.Natural;

	// The app lays its own text out.
	[Export("setBaseWritingDirection:forRange:")]
	public void SetBaseWritingDirectionforRange(NSWritingDirection writingDirection, UITextRange range)
	{
	}

	[Export("firstRectForRange:")]
	public CGRect GetFirstRectForRange(UITextRange range) => CGRect.Empty;

	[Export("caretRectForPosition:")]
	public CGRect GetCaretRectForPosition(UITextPosition? position) => CGRect.Empty;

	[Export("selectionRectsForRange:")]
	public UITextSelectionRect[] GetSelectionRects(UITextRange range) => [];

	[Export("closestPositionToPoint:")]
	public UITextPosition GetClosestPositionToPoint(CGPoint point) => EndOfDocument;

	[Export("closestPositionToPoint:withinRange:")]
	public UITextPosition GetClosestPositionToPoint(CGPoint point, UITextRange withinRange) =>
		new KaldraTextPosition(Offsets(withinRange).End);

	[Export("characterRangeAtPoint:")]
	public UITextRange GetCharacterRangeAtPoint(CGPoint point) => new KaldraTextRange(_text.Marked.Length, _text.Marked.Length);

	// Commit what is being marked from this side, telling the keyboard first, so its input method drops the word it was
	// composing rather than going on rewriting text the app has moved on from.
	private void CommitMarkedText()
	{
		if (_text.Marked.Length == 0)
			return;
		var keyboard = WeakInputDelegate is { } weak ? Runtime.GetINativeObject<IUITextInputDelegate>(weak.Handle, false) : null;
		keyboard?.SelectionWillChange(this);
		keyboard?.TextWillChange(this);
		_text.Unmark();
		keyboard?.TextDidChange(this);
		keyboard?.SelectionDidChange(this);
	}

	// A position or range from UIKit, as offsets clamped to the document. Every one it holds came from this view; anything
	// else stands for the end.
	private int Offset(UITextPosition? position) =>
		position is KaldraTextPosition at ? _text.Clamp(at.Offset) : _text.Marked.Length;

	private (int Start, int End) Offsets(UITextRange? range) =>
		range is KaldraTextRange r ? (_text.Clamp(r.StartOffset), _text.Clamp(r.EndOffset)) : (_text.Marked.Length, _text.Marked.Length);

	// Milliseconds on the clock UIKit stamps touches with, the time since the device started.
	private static long Now() => (long)(NSProcessInfo.ProcessInfo.SystemUptime * 1000);
}
