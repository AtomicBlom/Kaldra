using BinaryVibrance.Kaldra.Backend.Metal;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Hosting;

using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>
/// Runs a Kaldra app on an iPhone's or iPad's screen: it brings the Metal engine up on its view's Metal layer once the view
/// has a size, and runs one frame per display refresh, on the main thread, where UIKit delivers touches too. A failure shows
/// its message in place of the frame and goes to the device's log.
/// </summary>
/// <remarks>
/// <para>
/// The engine, its surface and the app live as long as the process. Unlike Android, iOS leaves the layer alone when the app
/// leaves the screen, but ends an app that uses the GPU there, so the frames stop and the GPU is drained first.
/// </para>
/// <para>
/// The on-screen keyboard comes up while the app wants text (a text field has focus) and goes when it stops. It covers the
/// view, which keeps its size; how much of the bottom of the view it covers reaches the app as
/// <c>KaldraApplication.InputPaneHeight</c>, for laying the page out clear of it.
/// </para>
/// <para>
/// A hardware keyboard's presses go to the first responder. While the app wants text that is the view, which takes text;
/// otherwise it is this controller, which takes keys alone, so no on-screen keyboard or shortcut bar comes up for them.
/// </para>
/// </remarks>
internal sealed class KaldraViewController : UIViewController
{
	private readonly IHostedApplication _app;
	private readonly string[] _args;
	private readonly IOSTouchPump _touches;
	private readonly IOSKeyboard _keyboard;
	private readonly IOSTextInput _text;
	private readonly NSObject _keyboardObserver;
	private KaldraMetalView? _view;
	private IEngine? _engine;
	private CADisplayLink? _link;
	private (int Width, int Height) _size;
	private bool _foreground;
	private bool _suspended;
	private bool _failed;
	private double _lastTimestamp;
	private double _totalSeconds;

	// Where the keyboard is going, in the coordinates of the screen it is on (null for the window's own), and how much of the
	// view it was last reported to cover, in pixels.
	private CGRect _keyboardFrame;
	private UIScreen? _keyboardScreen;
	private float _inputPaneHeight;

	public KaldraViewController(IHostedApplication app, string[] args)
	{
		_app = app;
		_args = args;
		_touches = new IOSTouchPump(app);
		_keyboard = new IOSKeyboard(app);
		_text = new IOSTextInput(app, _keyboard);
		// Every change in the keyboard's frame comes with the frame it ends at: coming up, going (off the screen), resized,
		// floating on an iPad (empty), or a hardware keyboard's shortcut bar in its place.
		_keyboardObserver = UIKeyboard.Notifications.ObserveWillChangeFrame(OnKeyboardFrame);
	}

	/// <summary>Physical pixels per layout unit: UIKit's points are the size Kaldra's layout units are.</summary>
	public float DisplayScale { get; private set; } = 1f;

	public override void LoadView() => View = _view = new KaldraMetalView(_touches, _keyboard, _text);

	public override bool PrefersStatusBarHidden() => true;

	// The responder that takes a hardware keyboard's keys while no text is wanted. Not a text input, so being first responder
	// brings no keyboard up.
	public override bool CanBecomeFirstResponder => true;

	public override void PressesBegan(NSSet<UIPress> presses, UIPressesEvent evt)
	{
		// The view passes on presses it had as first responder; the app already has them.
		if (_view is { IsFirstResponder: true })
		{
			base.PressesBegan(presses, evt);
			return;
		}
		// No text input takes text, so the keys' own characters are what they type. Presses that are no keys of the app's go
		// on up the responder chain.
		if (!_keyboard.Began(presses, typeCharacters: true, composing: false))
			base.PressesBegan(presses, evt);
	}

	// Every press ends here that began here, whoever is first responder by then; one the view had is already let go.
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

	public override bool PrefersHomeIndicatorAutoHidden => true;

	// A swipe from an edge is the game's first, and the system's if it's made again.
	public override UIRectEdge PreferredScreenEdgesDeferringSystemGestures => UIRectEdge.All;

	public override void ViewDidLayoutSubviews()
	{
		base.ViewDidLayoutSubviews();
		if (_failed || _view is not { Window: { } window } view)
			return;

		var scale = window.Screen.Scale;
		DisplayScale = (float)scale;
		view.ContentScaleFactor = scale;
		var (width, height) = ((int)(view.Bounds.Width * scale), (int)(view.Bounds.Height * scale));
		if (width <= 0 || height <= 0 || (width, height) == _size)
			return;
		_size = (width, height);
		view.MetalLayer.DrawableSize = new CGSize(width, height);

		try
		{
			if (_engine is null)
			{
				BringUpEngine(view, window.Screen, width, height);
			}
			else
			{
				_engine.Resize(width, height);
				_app.Resize(width, height);
			}
			ReportSafeArea();
			ReportInputPane();
			StartFrames();
		}
		catch (Exception ex)
		{
			Fail(_engine is null ? "bringing the engine up" : "resizing", ex);
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			_keyboardObserver.Dispose(); // the token stops its observer when disposed
		}
		base.Dispose(disposing);
	}

	public override void ViewSafeAreaInsetsDidChange()
	{
		base.ViewSafeAreaInsetsDidChange();
		ReportSafeArea();
	}

	/// <summary>The app came on screen: its frames may run.</summary>
	public void EnterForeground()
	{
		_foreground = true;
		if (_suspended)
		{
			_suspended = false;
			_app.Resume();
		}
		StartFrames();
	}

	/// <summary>The app left the screen. iOS may end the process from here with no further call, so the app saves now.</summary>
	public void EnterBackground()
	{
		_foreground = false;
		StopFrames();
		if (_engine is not { } engine)
			return;
		try
		{
			engine.WaitIdle();
			_suspended = true;
			_app.Suspend();
		}
		catch (Exception ex)
		{
			Log($"The app failed while suspending: {ex}");
		}
	}

	/// <summary>The app gained or lost the user's attention: a call or the app switcher takes it with the app still on screen.</summary>
	public void SetActive(bool active)
	{
		if (!active)
		{
			// What is held now never gets its release. The way to the background passes through here too.
			_touches.ReleaseAll();
			_keyboard.ReleaseAll((long)(NSProcessInfo.ProcessInfo.SystemUptime * 1000));
		}
		_app.SetFocus(active);
	}

	private void BringUpEngine(KaldraMetalView view, UIScreen screen, int width, int height)
	{
		_app.SetArgs(_args);
		var options = _app.ReadOptions();

		// The app's shaders, and its UI library's, are embedded in their assemblies, as on Android.
		var settings = new MetalEngineSettings { ShaderResolver = EmbeddedShaders.Resolve };
		options.EngineSettings.CopyBaseSettingsTo(settings);
		settings.PreferredBackend = "Metal";
		if (settings.HdrOutput && !CanShowHdr(screen))
		{
			KaldraLog.Warning("[ios] HDR output was asked for, but this screen can't show extended dynamic range, which takes headroom above SDR white and iOS 16; presenting SDR.");
			settings.HdrOutput = false;
		}

		_engine = new MetalBackend().Create(new MetalSurface(view.MetalLayer.Handle), width, height, settings);
		Log($"Kaldra running on {_engine.DeviceName} ({_engine.BackendName}) at {width}x{height}, display scale {DisplayScale:0.##}");

		_app.Load(_engine, new IOSHostControl(this));
		_app.Resize(width, height);
	}

	// Whether the screen can show more than SDR white, as the desktop host asks whether the window's monitor is in HDR: a
	// layer can present extended range on any screen, and one with no headroom clips everything above SDR white. The
	// potential headroom is the brightest the screen can show over SDR white, a property of iOS 16, before which a layer
	// shows no extended range at all.
	private static bool CanShowHdr(UIScreen screen) => OperatingSystem.IsIOSVersionAtLeast(16) && screen.PotentialEdrHeadroom > 1;

	private void ReportSafeArea()
	{
		if (_view is null)
			return;
		var insets = _view.SafeAreaInsets;
		_app.SetSafeArea(new ScreenInsets((float)insets.Left * DisplayScale, (float)insets.Top * DisplayScale,
			(float)insets.Right * DisplayScale, (float)insets.Bottom * DisplayScale));
	}

	private void OnKeyboardFrame(object? sender, UIKeyboardEventArgs e)
	{
		_keyboardFrame = e.FrameEnd;
		// From iOS 16.1 the notification comes from the screen the keyboard is on, whose coordinates its frame is in.
		_keyboardScreen = e.Notification.Object as UIScreen;
		ReportInputPane();
	}

	// Tell the app how much of the bottom of the view the keyboard covers, in the drawable's pixels. The view keeps its size:
	// the keyboard covers it, as it covers the surface on Android. Its frame is clipped to the view, so a window that only
	// partly reaches down to it (an iPad's Stage Manager, Split View) hears only what it covers; and only a keyboard along
	// the bottom edge counts, so one floating over the middle of an iPad covers nothing the app should lay out around.
	private void ReportInputPane()
	{
		if (_view is not { Window: { } window } view)
			return;
		var screen = _keyboardScreen ?? window.Screen;
		var frame = view.ConvertRectFromCoordinateSpace(_keyboardFrame, screen.CoordinateSpace);
		var bounds = view.Bounds;
		var top = Math.Max((double)bounds.Top, (double)frame.Top);
		var bottom = Math.Min((double)bounds.Bottom, (double)frame.Bottom);
		var overlaps = frame.Width > 0 && frame.Height > 0
			&& Math.Max((double)bounds.Left, (double)frame.Left) < Math.Min((double)bounds.Right, (double)frame.Right)
			&& top < bottom;
		var points = overlaps && bottom >= (double)bounds.Bottom - 0.5 ? (double)bounds.Bottom - top : 0;
		var pixels = (float)(points * DisplayScale);
		if (pixels != _inputPaneHeight)
			Log(pixels > 0 ? $"on-screen keyboard up, covering {pixels:0} px" : "on-screen keyboard down");
		_inputPaneHeight = pixels;
		_app.SetInputPaneHeight(pixels);
	}

	private void StartFrames()
	{
		if (_link is not null || !_foreground || _engine is null || _failed)
			return;
		_touches.Accepting = true;
		_keyboard.Accepting = true;
		_text.Accepting = true;
		_lastTimestamp = 0; // the time off screen is not a frame's delta
		_link = CADisplayLink.Create(Frame);
		_link.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
	}

	private void StopFrames()
	{
		// Nothing drains the app's input queue until frames run again.
		_touches.Accepting = false;
		_keyboard.Accepting = false;
		_text.Accepting = false;
		_link?.Invalidate();
		_link = null;
	}

	private void Frame()
	{
		if (_link is null)
			return;
		var timestamp = _link.Timestamp;
		var delta = _lastTimestamp == 0 ? 1.0 / 60.0 : timestamp - _lastTimestamp;
		var first = _totalSeconds == 0;
		_lastTimestamp = timestamp;
		_totalSeconds += delta;
		try
		{
			_app.Tick(new FrameTime(delta, _totalSeconds));
		}
		catch (Exception ex)
		{
			Fail("running a frame", ex);
			return;
		}
		if (_view is { } view)
		{
			view.UpdateTextInput(_app.WantsTextInput);
			// Someone takes a hardware keyboard's keys: the view while it takes text, this controller otherwise (as when the
			// app stops wanting text, or the user puts the keyboard away).
			if (!view.IsFirstResponder && !IsFirstResponder)
				BecomeFirstResponder();
		}
		if (first)
			Log("Kaldra ran its first frame");
	}

	// Stop the frames and put what went wrong on the screen, where a device with no debugger attached still shows it.
	private void Fail(string doing, Exception ex)
	{
		_failed = true;
		StopFrames();
		_view?.UpdateTextInput(false); // the keyboard goes, so it covers none of the message
		var message = $"Kaldra failed {doing}:\n\n{ex}";
		Log(message);
		View!.AddSubview(new UITextView(View.Bounds)
		{
			Text = message,
			Editable = false,
			TextColor = UIColor.White,
			BackgroundColor = UIColor.FromRGB(40, 10, 10),
			Font = UIFont.SystemFontOfSize(13),
			AutoresizingMask = UIViewAutoresizing.FlexibleDimensions,
		});
	}

	// The console goes to the device's log, under the app's name.
	private static void Log(string message) => Console.WriteLine(message);
}
