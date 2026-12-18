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
/// The engine, its surface and the app live as long as the process. Unlike Android, iOS leaves the layer alone when the app
/// leaves the screen, but ends an app that uses the GPU there, so the frames stop and the GPU is drained first.
/// </remarks>
internal sealed class KaldraViewController : UIViewController
{
	private readonly IHostedApplication _app;
	private readonly string[] _args;
	private readonly IOSTouchPump _touches;
	private KaldraMetalView? _view;
	private IEngine? _engine;
	private CADisplayLink? _link;
	private (int Width, int Height) _size;
	private bool _foreground;
	private bool _suspended;
	private bool _failed;
	private double _lastTimestamp;
	private double _totalSeconds;

	public KaldraViewController(IHostedApplication app, string[] args)
	{
		_app = app;
		_args = args;
		_touches = new IOSTouchPump(app);
	}

	/// <summary>Physical pixels per layout unit: UIKit's points are the size Kaldra's layout units are.</summary>
	public float DisplayScale { get; private set; } = 1f;

	public override void LoadView() => View = _view = new KaldraMetalView(_touches);

	public override bool PrefersStatusBarHidden() => true;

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
			StartFrames();
		}
		catch (Exception ex)
		{
			Fail(_engine is null ? "bringing the engine up" : "resizing", ex);
		}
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
			_touches.ReleaseAll();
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

	private void StartFrames()
	{
		if (_link is not null || !_foreground || _engine is null || _failed)
			return;
		_touches.Accepting = true;
		_lastTimestamp = 0; // the time off screen is not a frame's delta
		_link = CADisplayLink.Create(Frame);
		_link.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
	}

	private void StopFrames()
	{
		_touches.Accepting = false; // nothing drains the app's input queue until frames run again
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
		if (first)
			Log("Kaldra ran its first frame");
	}

	// Stop the frames and put what went wrong on the screen, where a device with no debugger attached still shows it.
	private void Fail(string doing, Exception ex)
	{
		_failed = true;
		StopFrames();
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
