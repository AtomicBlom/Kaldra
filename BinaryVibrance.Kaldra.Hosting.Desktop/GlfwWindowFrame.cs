using Silk.NET.GLFW;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace BinaryVibrance.Kaldra.Hosting.Desktop;

/// <summary>
/// The window's frame through GLFW itself. Silk.NET's own window moves and sizes in two steps, and puts a fullscreen window on the main
/// screen whichever it was on.
/// </summary>
internal sealed unsafe class GlfwWindowFrame : IWindowFrame
{
	private readonly Glfw _glfw = GlfwProvider.GLFW.Value;
	private readonly WindowHandle* _window;

	public event Action? Moved;

	public event Action? ScreensChanged;

	public bool CanBePlaced { get; }

	public GlfwWindowFrame(IWindow window)
	{
		_window = (WindowHandle*)(window.Native?.Glfw ?? throw new InvalidOperationException("The desktop host needs a GLFW window, and the windowing platform made another."));
		CanBePlaced = window.Native.Wayland is null;
		window.Move += _ => Moved?.Invoke();
		window.Resize += _ => Moved?.Invoke();
		_glfw.SetMonitorCallback((_, _) => ScreensChanged?.Invoke());
	}

	public Rectangle<int> Place
	{
		get
		{
			// Wayland tells no window where it is, and Silk.NET keeps each error that comes of asking
			var (x, y) = (0, 0);
			if (CanBePlaced)
				_glfw.GetWindowPos(_window, out x, out y);
			_glfw.GetWindowSize(_window, out var width, out var height);
			return new Rectangle<int>(x, y, width, height);
		}
	}

	public IReadOnlyList<Rectangle<int>> Screens
	{
		get
		{
			var monitors = _glfw.GetMonitors(out var count);
			var screens = new Rectangle<int>[count];
			for (var i = 0; i < count; i++)
			{
				_glfw.GetMonitorPos(monitors[i], out var x, out var y);
				var mode = _glfw.GetVideoMode(monitors[i]);
				screens[i] = new Rectangle<int>(x, y, mode->Width, mode->Height);
			}
			return screens;
		}
	}

	public bool IsMaximized => _glfw.GetWindowAttrib(_window, WindowAttributeGetter.Maximized);

	public void Maximize() => _glfw.MaximizeWindow(_window);

	public void Restore() => _glfw.RestoreWindow(_window);

	public void SetBorder(bool hasBorder) => _glfw.SetWindowAttrib(_window, WindowAttributeSetter.Decorated, hasBorder);

	public void MoveTo(Rectangle<int> place)
	{
		_glfw.SetWindowMonitor(_window, null, place.Origin.X, place.Origin.Y, place.Size.X, place.Size.Y, Glfw.DontCare);
		// On Windows, GLFW leaves a window without a border in the style it had with a screen to itself, which its button on the
		// taskbar can't minimize. Taking its border off again gives it its own
		if (!_glfw.GetWindowAttrib(_window, WindowAttributeGetter.Decorated))
			SetBorder(false);
	}

	public void TakeScreen(int screen)
	{
		var monitor = _glfw.GetMonitors(out _)[screen];
		var mode = _glfw.GetVideoMode(monitor);
		_glfw.SetWindowMonitor(_window, monitor, 0, 0, mode->Width, mode->Height, mode->RefreshRate);
	}
}
