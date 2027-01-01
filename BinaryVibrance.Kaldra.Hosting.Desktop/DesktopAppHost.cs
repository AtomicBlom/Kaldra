using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Hosting.Desktop.Sdl;

using Silk.NET.Input;
using Silk.NET.Input.Glfw;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Silk.NET.Windowing.Glfw;

namespace BinaryVibrance.Kaldra.Hosting.Desktop;

/// <summary>
/// The desktop <see cref="IAppHost"/>: creates a Silk.NET window for whichever backend shipped with the app,
/// brings up the engine, and drives the application's frame loop until the window closes. Backend-neutral — it
/// names no backend type; it reads whichever backends have already self-registered into
/// <see cref="Backends.Available"/> (the Kaldra SDK's generated bootstrap forces their module initializers to
/// run), falling back to a reflective <c>BinaryVibrance.Kaldra.Backend.*.dll</c> scan under JIT only if none did, then picks the
/// first available and branches on its <see cref="IRenderBackend.Name"/> to build the right window surface.
/// </summary>
public sealed class DesktopAppHost : IAppHost
{
#pragma warning disable CA2255 // ModuleInitializer is the intended self-registration hook, matching the backends.
	[ModuleInitializer]
	internal static void Register()
	{
		Sdl3.InstallResolver();   // before any of this assembly's code is compiled (Sdl3.InstallResolver says why)
		AppHost.Register(new DesktopAppHost());
	}
#pragma warning restore CA2255

	public string Name => "Desktop";

	public void Run(KaldraApplication app, string[] args)
	{
		ArgumentNullException.ThrowIfNull(app);
		var driver = (IHostedApplication)app;

		// Silk.NET discovers its windowing and input platforms by reflection, which NativeAOT trims away: unregistered,
		// Window.Create and CreateInput throw for want of a platform. Under JIT the discovery still runs and finds GLFW too,
		// which lists its input platform twice. That is harmless: CreateInput uses the first that fits the window.
		GlfwWindowing.RegisterPlatform();
		GlfwInput.RegisterPlatform();

		var hostOptions = HostOptions.Parse(args);
		if (hostOptions.ShowHelp)
		{
			Console.WriteLine(HostOptions.Usage);
			return;
		}

		// Hand the app its own (non-host) flags before Configure runs, so an app can parse them in Configure.
		driver.SetArgs(hostOptions.AppArgs);

		var options = driver.ReadOptions();
		// Apply before ResolveBackend/engine creation so --backend/--vsync/--max-fps/--hdr/--watch-shaders take
		// effect; --backend overrides the app's own preference, the rest are the command line's to own outright.
		hostOptions.ApplyTo(options.EngineSettings);

		var backend = ResolveBackend(options.EngineSettings.PreferredBackend);
		// Record which backend actually got resolved (the app may have left PreferredBackend unset).
		options.EngineSettings.PreferredBackend = backend.Name;

		// A context-less window for DirectX12 (it binds its swapchain to the raw HWND); a Vulkan-surface window
		// otherwise. Both option sets are plain Silk types, so this needs no backend reference — only the name.
		// FramesPerSecond caps the render loop to EngineSettings.MaxFramesPerSecond (0 = unlimited) — the host, not
		// the engine, applies the cap.
		var size = new Vector2D<int>(options.Width, options.Height);
		var isDirectX12 = string.Equals(backend.Name, "DirectX12", StringComparison.OrdinalIgnoreCase);
		var fps = options.EngineSettings.MaxFramesPerSecond;
		// Under OnDemand the window is event-driven: it sleeps between events instead of running the loop at a fixed
		// interval, and RequestRender (WindowHostControl below) wakes it via ContinueEvents. FramesPerSecond still
		// caps the rate. Continuous keeps the default fixed-interval loop.
		var eventDriven = options.RenderMode == RenderMode.OnDemand;
		var windowOptions = isDirectX12
			? WindowOptions.Default with { Size = size, Title = options.Title, API = GraphicsAPI.None, FramesPerSecond = fps }
			: WindowOptions.DefaultVulkan with { Size = size, Title = options.Title, FramesPerSecond = fps };
		var window = Window.Create(windowOptions with { IsEventDriven = eventDriven, IsVisible = false });
		window.Initialize();
		var placement = new WindowPlacement(new GlfwWindowFrame(window.Native));
		placement.Open(options.WindowMode, () => window.IsVisible = true);

		object surface = isDirectX12
			? window.Native?.Win32?.Hwnd ?? throw new InvalidOperationException("The DirectX12 backend needs the window's Win32 HWND, which the platform did not expose.")
			: window.VkSurface ?? throw new InvalidOperationException("The Vulkan backend needs the window's surface, which the windowing platform did not expose.");

		// HDR output only where the window's monitor is in HDR, on every backend alike: a surface or swapchain able to present
		// scRGB says nothing about the monitor, which composes it down to SDR when it isn't. Where the monitor can't be
		// asked (off Windows), the backend goes by what its surface offers.
		if (options.EngineSettings.HdrOutput && DisplayOutput.IsHdr(window.Native?.Win32?.Hwnd ?? 0) == false)
		{
			KaldraLog.Warning("HDR output was asked for, but the window's monitor is not in HDR; presenting SDR.");
			options.EngineSettings.HdrOutput = false;
		}
		using var engine = backend.Create(surface, window.FramebufferSize.X, window.FramebufferSize.Y, options.EngineSettings);

		// The input context comes first: the host control reaches the clipboard through its keyboard. It is closed as the
		// window closes (below), not at the end of this method: Silk's Run() resets the window as it returns, destroying
		// GLFW's window, and the context's disposal puts its callbacks back on that window, so disposing it after Run
		// would read through the freed handle (an access violation in glfwSetMouseButtonCallback).
		var inputContext = window.CreateInput();
		// Closed by the window's Closing (below). Where Load or a frame throws instead, the window never closes, and Silk
		// resets it only when Run returns normally, so this using closes the input on a window that is still alive.
		using var input = new WindowInput(inputContext);
		// The system's file dialogs through SDL 3, where it ships beside the app; each answer wakes the window
		var dialogs = SdlFileDialogs.TryCreate(window.ContinueEvents, out var noDialogs);
		if (dialogs is null)
			KaldraLog.Info($"no file dialogs: {noDialogs}");
		IHostControl host = new WindowHostControl(window, placement, inputContext, window.Native?.Win32?.Hwnd ?? 0, dialogs);
		driver.Load(engine, host);
		// Files dropped on the window, raised by GLFW as it reads the window's events, on the main thread
		window.FileDrop += paths => driver.DropFiles(paths);

		// The host reports the initial size before the first frame, exactly like every later resize.
		driver.Resize(window.FramebufferSize.X, window.FramebufferSize.Y);

		// Gamepads through SDL 3 where it is there and starts (the BinaryVibrance.Kaldra.SDL3 package ships it), GLFW's otherwise, never both.
		SdlGamepadPump? padPump = null;
		if (hostOptions.Pads == GamepadSource.Sdl)
		{
			padPump = SdlGamepadPump.TryCreate(driver.QueueInput, driver.Rumble, out var why);
			KaldraLog.Info(padPump is null ? $"gamepads through GLFW: {why}" : $"gamepads through SDL {padPump.Version}");
		}

		// Pump the window's platform input devices into the app's neutral input queue. The pump takes the input
		// context (not the window), so a host with its own window can reuse it against its own context.
		input.Pads = padPump;
		var inputPump = new DesktopInputPump(inputContext, driver, gamepads: padPump is null);
		input.Pump = inputPump;
		// A touch screen, which GLFW doesn't read, from the window's own pointer messages, a finger a contact
		var hwnd = window.Native?.Win32?.Hwnd ?? 0;
		Win32TouchPump? touchPump = null;
		if (OperatingSystem.IsWindows())
		{
			touchPump = Win32TouchPump.TryCreate(hwnd, driver.QueueInput, out var noTouch);
			KaldraLog.Info(touchPump is null ? $"no touch: {noTouch}" : "touch through the window's pointer messages");
		}
		input.Touch = touchPump;
		// Closing is raised synchronously by Close, so an app that calls RequestExit from inside Tick closes its input
		// there and then, mid-frame: nothing after Tick in the frame below touches the input again.
		window.Closing += input.Dispose;

		// A 0x0 framebuffer (minimized) has nothing to render into — skip both the engine resize and driver.Resize
		// so SurfaceSize keeps the last non-zero size, and skip Tick entirely while it stays minimized.
		// Minimizing is the desktop's leaving the screen: the app is suspended until the window is restored.
		var minimized = false;
		window.FramebufferResize += fb =>
		{
			var wasMinimized = minimized;
			minimized = fb.X == 0 || fb.Y == 0;
			if (minimized)
			{
				if (!wasMinimized)
					driver.Suspend();
				return;
			}
			if (wasMinimized)
				driver.Resume();
			engine.Resize(fb.X, fb.Y);
			driver.Resize(fb.X, fb.Y);
		};
		window.FocusChanged += focused =>
		{
			// The OS drops the ups for anything held across a focus loss (alt-tab), so synthesize releases to keep
			// held keys/buttons from being stranded down.
			if (!focused && !input.Closed)
			{
				inputPump.ReleaseAllHeld();
				touchPump?.ReleaseAllHeld();
			}
			if (!input.Closed)
				padPump?.SetFocus(focused);
			driver.SetFocus(focused);
		};

		// The interactive frame loop: the window owns the pacing (capped by MaxFramesPerSecond above); each callback
		// advances the app one frame until it calls Exit() (RequestExit closes the window) or the window is closed.
		// Headless verification of a hosted app is done by in-process tests driving the engine offscreen, not by a
		// capture/smoke mode on this production host.
		// Where the desktop shows SDR white on the window's monitor, for an HDR frame's paper white, and the brightest it
		// shows, for its highlights: asked once a second, on the thread pool, so moving the window to another monitor or
		// moving Windows' "SDR content brightness" slider follows.
		// Only Windows reports either, and only for a window it has a handle for (hwnd, above); elsewhere they stay null and
		// nothing is asked.
		var askDisplay = OperatingSystem.IsWindows() && hwnd != 0;
		// Made once: the window, and so what is asked, doesn't change from one question to the next
		Func<(float? White, float? Peak)> queryDisplay = () => (SdrWhiteLevel.Nits(hwnd), DisplayOutput.PeakNits(hwnd));
		var sinceWhite = double.MaxValue;
		Task<(float? White, float? Peak)>? luminance = null;
		var luminanceFailed = false;
		var total = 0.0;
		window.Render += delta =>
		{
			// A dialog's answer goes to the app between frames, even while the window is minimized
			dialogs?.Update();
			if (minimized)
				return;
			placement.Update();
			total += delta;
			// Asked off the frame's thread: a DXGI factory and the display configuration take milliseconds, too long for a
			// frame to wait on. The answer is taken on the next frame after it arrives. A query that
			// throws costs only its answer, never the frame: the levels stay as they were and it is asked again next
			// second, with the failure logged the first time.
			if (luminance is { IsCompleted: true } asked)
			{
				luminance = null;
				if (asked.IsCompletedSuccessfully)
				{
					var (nits, peak) = asked.Result;
					// A null answer goes through too: a monitor that can't say replaces one that could, rather than keeping its level.
					if (nits != engine.DisplaySdrWhiteNits)
					{
						engine.DisplaySdrWhiteNits = nits;
						KaldraLog.Info(nits is { } white ? $"SDR white on the window's monitor: {white:F0} nits" : "the window's monitor reports no SDR white");
					}
					if (peak != engine.DisplayPeakNits)
					{
						engine.DisplayPeakNits = peak;
						KaldraLog.Info(peak is { } brightest ? $"the window's monitor peaks at {brightest:F0} nits" : "the window's monitor reports no peak");
					}
				}
				else if (!luminanceFailed)
				{
					luminanceFailed = true;
					KaldraLog.Warning($"Asking the window's monitor for its SDR white and peak failed; keeping the last levels: {asked.Exception?.GetBaseException().Message}");
				}
			}
			if (askDisplay && (sinceWhite += delta) >= 1.0 && luminance == null)
			{
				sinceWhite = 0.0;
				luminance = Task.Run(queryDisplay);
			}
			inputPump.Update(delta);
			if (!input.Closed)
				padPump?.Update(delta);
			driver.Tick(new FrameTime(delta, total));
		};

		window.Run();

		driver.Unload();
		engine.WaitIdle();
	}

	// The Kaldra SDK generates a [ModuleInitializer] into the app (KaldraBackendBootstrap.g.cs) that forces every
	// selected backend's module constructor via a compile-time typeof, so Backends.Available is normally
	// already populated by the time this runs — no scan needed. Only a non-SDK/hand-authored project (no generated
	// bootstrap) or a plugin DLL dropped beside the app falls through to the reflective scan below, and only under
	// JIT: Assembly.LoadFrom throws NotSupportedException on NativeAOT, so the scan is skipped entirely there
	// (IsDynamicCodeSupported == false) rather than risk that exception crashing startup.
	private static IRenderBackend ResolveBackend(string? preferredBackend)
	{
		var backends = Backends.Available;
		if (backends.Count == 0 && RuntimeFeature.IsDynamicCodeSupported)
			backends = ScanForBackends();

		if (backends.Count == 0)
			throw new InvalidOperationException(
				"No rendering backend is available. Ensure a Kaldra backend package (BinaryVibrance.Kaldra.Backend.Vulkan / " +
				"BinaryVibrance.Kaldra.Backend.DirectX12) ships with the app — the Kaldra SDK adds one for the target RID.");

		if (preferredBackend is not null)
			foreach (var candidate in backends)
				if (string.Equals(candidate.Name, preferredBackend, StringComparison.OrdinalIgnoreCase))
					return candidate;

		return backends[0];
	}

	// JIT-only fallback: load every BinaryVibrance.Kaldra.Backend.*.dll beside the app and run its module initializer so the
	// backend self-registers. LoadFrom alone doesn't fire a module initializer (that's lazy, on first type
	// access), so RunModuleConstructor forces it — mirroring how the SDK-generated app bootstrap registers the
	// host. Broadened to swallow NotSupportedException too, in case a caller invokes this without the
	// IsDynamicCodeSupported guard.
	[UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode",
		Justification = "Reached only under RuntimeFeature.IsDynamicCodeSupported (JIT). A NativeAOT or trimmed app " +
			"registers its backends through the SDK-generated KaldraBackendBootstrap module initializer, which roots the " +
			"backend assemblies statically, so Backends.Available is already populated and this reflective scan is unreachable.")]
	private static IReadOnlyList<IRenderBackend> ScanForBackends()
	{
		foreach (var dll in Directory.EnumerateFiles(AppContext.BaseDirectory, "BinaryVibrance.Kaldra.Backend.*.dll"))
		{
			try
			{
				var assembly = Assembly.LoadFrom(dll);
				RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
			}
			catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or TypeInitializationException or NotSupportedException)
			{
				// Not a loadable managed backend (or its initializer opted out) — skip; a real backend still registers.
			}
		}

		return Backends.Available;
	}

	// The window's input context and the pumps reading it (its keyboards and mice, SDL's pads, the window's touches),
	// closed once, by whichever comes first: the window's Closing, or the end of Run's scope when Load or a frame throws.
	private sealed class WindowInput(IInputContext context) : IDisposable
	{
		public DesktopInputPump? Pump { get; set; }
		public SdlGamepadPump? Pads { get; set; }
		public Win32TouchPump? Touch { get; set; }

		public bool Closed { get; private set; }

		public void Dispose()
		{
			if (Closed)
				return;
			Closed = true;
			Touch?.Dispose();
			Pump?.Dispose();
			Pads?.Dispose();
			context.Dispose();
		}
	}

	// Wraps the Silk.NET window as the app's control channel back to the host — RequestExit closes the window,
	// which unwinds window.Run() and lets Run's teardown (Unload + WaitIdle) proceed. Made on the thread that runs the
	// window, which is the only one GLFW lets reach the clipboard.
	private sealed class WindowHostControl(IWindow window, WindowPlacement placement, IInputContext input, nint hwnd, SdlFileDialogs? dialogs) : IHostControl
	{
		private readonly int _mainThreadId = Environment.CurrentManagedThreadId;

		public void RequestExit() => window.Close();

		// Wake the event-driven loop so the next frame renders (a no-op effect when not event-driven). Thread-safe
		// per Silk's ContinueEvents contract, so an app may invalidate from an off-thread callback.
		public void RequestRender() => window.ContinueEvents();

		// On Windows, the DPI of the monitor the window is on: GLFW makes the process per-monitor DPI aware, so the window's
		// pixels are physical ones and a 200% display reports 192. Elsewhere a framebuffer larger than the window's size, as
		// on a Retina display, says how many pixels make a unit. Asked each call, so moving the window between monitors follows.
		public float DisplayScale
		{
			get
			{
				if (OperatingSystem.IsWindows() && hwnd != 0 && User32.GetDpiForWindow(hwnd) is var dpi and > 0)
					return dpi / 96f;
				var size = window.Size;
				var framebuffer = window.FramebufferSize;
				return size.X > 0 && framebuffer.X > 0 ? framebuffer.X / (float)size.X : 1f;
			}
		}

		// Silk reaches the system clipboard through a keyboard (GLFW's is the window's); with none attached there is no clipboard.
		public string? GetClipboardText()
		{
			ThrowIfNotMainThread(nameof(GetClipboardText));
			return input.Keyboards.Count > 0 ? input.Keyboards[0].ClipboardText : null;
		}

		public bool SetClipboardText(string text)
		{
			ThrowIfNotMainThread(nameof(SetClipboardText));
			if (input.Keyboards.Count == 0)
				return false;
			input.Keyboards[0].ClipboardText = text;
			return true;
		}

		public bool CanFullscreen => true;

		public bool IsFullscreen => placement.Mode != WindowMode.Windowed;

		// One that is borderless fills the screen already, and stays as it is
		public bool SetFullscreen(bool on) => SetWindowMode(!on ? WindowMode.Windowed : IsFullscreen ? placement.Mode : WindowMode.Fullscreen);

		public IReadOnlyList<WindowMode> WindowModes => placement.Modes;

		public WindowMode WindowMode => placement.Mode;

		// Done before the next frame, which a window that sleeps between events has to be woken for
		public bool SetWindowMode(WindowMode mode)
		{
			if (!WindowModes.Contains(mode))
				return false;
			placement.Ask(mode);
			window.ContinueEvents();
			return true;
		}

		public bool CanLockPointer => input.Mice.Count > 0;

		public bool IsPointerLocked => input.Mice.Count > 0 && input.Mice[0].Cursor.CursorMode is CursorMode.Disabled or CursorMode.Raw;

		// GLFW's disabled cursor is hidden and held in the window while its position moves without bound, which the input
		// pump reports as ordinary pointer moves; raw motion, where the platform has it, leaves out the OS's acceleration.
		public bool SetPointerLocked(bool locked)
		{
			if (input.Mice.Count == 0)
				return false;
			foreach (var mouse in input.Mice)
			{
				var cursor = mouse.Cursor;
				cursor.CursorMode = !locked ? CursorMode.Normal
					: cursor.IsSupported(CursorMode.Raw) ? CursorMode.Raw
					: CursorMode.Disabled;
			}
			return true;
		}

		public bool CanShowFileDialogs => dialogs is not null;

		public void ShowFileDialog(FileDialog dialog, Action<IReadOnlyList<string>?> done)
		{
			ThrowIfNotMainThread(nameof(ShowFileDialog));
			if (dialogs is null)
				done(null);
			else
				dialogs.Show(dialog, done);
		}

		// GLFW's clipboard calls are main-thread only; from another thread they fail or corrupt its state without a word.
		private void ThrowIfNotMainThread(string member)
		{
			if (Environment.CurrentManagedThreadId == _mainThreadId)
				return;
			throw new InvalidOperationException(
				$"IHostControl.{member} was called from thread {Environment.CurrentManagedThreadId}, but the desktop host's clipboard " +
				$"is reached only from its main thread ({_mainThreadId}), the one the app's frames run on. Marshal the call onto it.");
		}

		// The content folder beside the app, where the Kaldra SDK copies an app's KaldraContent.
		public Stream OpenContent(string path)
		{
			var file = Path.Combine(AppContext.BaseDirectory, "content", path);
			if (!File.Exists(file))
				throw new FileNotFoundException($"The app has no content at '{path}' (looked for {file}).", file);
			return File.OpenRead(file);
		}
	}
}
