using CoreAnimation;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>
/// The view the frame is drawn on, whose layer is the <see cref="CAMetalLayer"/> the engine presents to. It takes the
/// touches, and is also what the keyboard types into: while the app wants text it is the first responder, which brings the
/// on-screen keyboard up, and a hardware keyboard's presses come to it.
/// </summary>
internal sealed partial class KaldraMetalView : UIView
{
	private readonly IOSTouchPump _touches;
	private readonly IOSKeyboard _keyboard;
	private readonly IOSTextInput _text;

	// Whether the app wants text: only then may the view be the first responder, so nothing else in UIKit brings the
	// keyboard up.
	private bool _takesText;

	// Whether a touch began since the last frame, which brings the keyboard back if the user put it away while the app still
	// wants text.
	private bool _touched;

	public KaldraMetalView(IOSTouchPump touches, IOSKeyboard keyboard, IOSTextInput text)
	{
		_touches = touches;
		_keyboard = keyboard;
		_text = text;
		MultipleTouchEnabled = true;
		Opaque = true;
	}

	public CAMetalLayer MetalLayer => (CAMetalLayer)Layer;

	[Export("layerClass")]
	public static Class LayerClass() => new(typeof(CAMetalLayer));

	public override bool CanBecomeFirstResponder => _takesText;

	/// <summary>
	/// Bring the on-screen keyboard up when the app starts wanting text, put it away when it stops, and bring it back on a
	/// touch when the user put it away while the app still wanted text. Called after each of the app's frames.
	/// </summary>
	public void UpdateTextInput(bool wants)
	{
		var touched = _touched;
		_touched = false;
		if (wants && (!_takesText || (touched && !IsFirstResponder)))
		{
			_takesText = true;
			_text.Reset(); // nothing marked carries over from the last field
			BecomeFirstResponder();
		}
		else if (!wants && _takesText)
		{
			_takesText = false;
			ResignFirstResponder();
			_text.Reset();
		}
	}

	public override void TouchesBegan(NSSet touches, UIEvent? evt)
	{
		if (_takesText)
		{
			_touched = true;
			// A touch ends what is being marked, as it does in UIKit's own text views: it may be moving the app's caret to
			// another field, which should start afresh.
			CommitMarkedText();
		}
		_touches.Began(this, touches);
	}

	public override void TouchesMoved(NSSet touches, UIEvent? evt) => _touches.Moved(this, touches);

	public override void TouchesEnded(NSSet touches, UIEvent? evt) => _touches.Ended(this, touches);

	public override void TouchesCancelled(NSSet touches, UIEvent? evt) => _touches.Canceled(this, touches);

	// A hardware keyboard's keys go to the app first, then on to the text system, which types what they type through this
	// view's text input: their characters are not sent from here, or the app would have them twice. While an input method is
	// composing, the keys are its own.
	public override void PressesBegan(NSSet<UIPress> presses, UIPressesEvent evt)
	{
		_keyboard.Began(presses, typeCharacters: false, composing: _text.Marked.Length > 0);
		base.PressesBegan(presses, evt);
	}

	public override void PressesEnded(NSSet<UIPress> presses, UIPressesEvent evt)
	{
		_keyboard.Ended(presses);
		base.PressesEnded(presses, evt);
	}

	public override void PressesCancelled(NSSet<UIPress> presses, UIPressesEvent evt)
	{
		_keyboard.Ended(presses);
		base.PressesCancelled(presses, evt);
	}
}
