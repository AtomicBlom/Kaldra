using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Input;

using Foundation;
using ObjCRuntime;
using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>
/// Turns UIKit's touches into the app's neutral input, as the Android host does: every finger is a contact of its own, and
/// an Apple Pencil is a pointer, whose tip is the left button.
/// </summary>
/// <remarks>Runs on the main thread, which the app's frames run on too, so it queues straight into the app.</remarks>
internal sealed class IOSTouchPump(IHostedApplication app)
{
	// The id the pen's pointer goes by. Fingers count up from 0.
	private const int PenId = 1000;

	// The fingers down, by the touch UIKit keeps for each from start to finish, and where each last was.
	private readonly Dictionary<NativeHandle, (int Id, float X, float Y)> _fingers = [];
	private NativeHandle _pen;

	/// <summary>
	/// Whether the app is taking frames, and so draining its input queue each one. While it is not, moves and new contacts
	/// are dropped rather than left to fill the queue; a lift still ends a contact already there.
	/// </summary>
	public bool Accepting { get; set; }

	public void Began(UIView view, NSSet touches)
	{
		if (!Accepting)
			return;
		foreach (var touch in touches.ToArray<UITouch>())
		{
			var (x, y, timestamp) = Where(view, touch);
			if (touch.Type != UITouchType.Stylus)
			{
				var id = FreeId();
				_fingers[touch.Handle] = (id, x, y);
				app.QueueInput(InputEvent.Touch(TouchPhase.Began, id, x, y, timestamp));
			}
			else if (_pen == NativeHandle.Zero)
			{
				_pen = touch.Handle;
				app.QueueInput(InputEvent.PointerMove(x, y, PenId, PointerDeviceType.Pen, timestamp));
				app.QueueInput(InputEvent.MouseButtonDown(MouseButton.Left, timestamp));
			}
		}
	}

	public void Moved(UIView view, NSSet touches)
	{
		if (!Accepting)
			return;
		foreach (var touch in touches.ToArray<UITouch>())
		{
			var (x, y, timestamp) = Where(view, touch);
			if (touch.Handle == _pen)
			{
				app.QueueInput(InputEvent.PointerMove(x, y, PenId, PointerDeviceType.Pen, timestamp));
			}
			else if (_fingers.TryGetValue(touch.Handle, out var finger))
			{
				_fingers[touch.Handle] = (finger.Id, x, y);
				app.QueueInput(InputEvent.Touch(TouchPhase.Moved, finger.Id, x, y, timestamp));
			}
		}
	}

	public void Ended(UIView view, NSSet touches)
	{
		foreach (var touch in touches.ToArray<UITouch>())
		{
			var (x, y, timestamp) = Where(view, touch);
			if (touch.Handle == _pen)
			{
				_pen = NativeHandle.Zero;
				app.QueueInput(InputEvent.PointerMove(x, y, PenId, PointerDeviceType.Pen, timestamp));
				app.QueueInput(InputEvent.MouseButtonUp(MouseButton.Left, timestamp));
			}
			else if (_fingers.Remove(touch.Handle, out var finger))
			{
				app.QueueInput(InputEvent.Touch(TouchPhase.Ended, finger.Id, x, y, timestamp));
			}
		}
	}

	public void Canceled(UIView view, NSSet touches)
	{
		foreach (var touch in touches.ToArray<UITouch>())
		{
			var (x, y, timestamp) = Where(view, touch);
			if (touch.Handle == _pen)
				ReleasePen(timestamp);
			else if (_fingers.Remove(touch.Handle, out var finger))
				app.QueueInput(InputEvent.Touch(TouchPhase.Canceled, finger.Id, x, y, timestamp));
		}
	}

	/// <summary>End every contact without it counting as a tap or a click, for the app losing the screen mid-touch.</summary>
	public void ReleaseAll()
	{
		foreach (var (id, x, y) in _fingers.Values)
			app.QueueInput(InputEvent.Touch(TouchPhase.Canceled, id, x, y));
		_fingers.Clear();
		if (_pen != NativeHandle.Zero)
			ReleasePen(0);
	}

	// Off the surface first, so what the pen pressed sees it leave and the release lands on nothing.
	private void ReleasePen(long timestamp)
	{
		_pen = NativeHandle.Zero;
		app.QueueInput(InputEvent.PointerMove(-1f, -1f, PenId, PointerDeviceType.Pen, timestamp));
		app.QueueInput(InputEvent.MouseButtonUp(MouseButton.Left, timestamp));
	}

	private int FreeId()
	{
		for (var id = 0; ; id++)
		{
			var taken = false;
			foreach (var finger in _fingers.Values)
				taken |= finger.Id == id;
			if (!taken)
				return id;
		}
	}

	// In the surface's pixels, which are finer than UIKit's points, and milliseconds.
	private static (float X, float Y, long Timestamp) Where(UIView view, UITouch touch)
	{
		var at = touch.LocationInView(view);
		var scale = view.ContentScaleFactor;
		return ((float)(at.X * scale), (float)(at.Y * scale), (long)(touch.Timestamp * 1000));
	}
}
