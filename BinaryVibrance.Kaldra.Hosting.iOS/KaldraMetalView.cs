using CoreAnimation;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>The view the frame is drawn on, whose layer is the <see cref="CAMetalLayer"/> the engine presents to. It takes the touches.</summary>
internal sealed class KaldraMetalView : UIView
{
	private readonly IOSTouchPump _touches;

	public KaldraMetalView(IOSTouchPump touches)
	{
		_touches = touches;
		MultipleTouchEnabled = true;
		Opaque = true;
	}

	public CAMetalLayer MetalLayer => (CAMetalLayer)Layer;

	[Export("layerClass")]
	public static Class LayerClass() => new(typeof(CAMetalLayer));

	public override void TouchesBegan(NSSet touches, UIEvent? evt) => _touches.Began(this, touches);

	public override void TouchesMoved(NSSet touches, UIEvent? evt) => _touches.Moved(this, touches);

	public override void TouchesEnded(NSSet touches, UIEvent? evt) => _touches.Ended(this, touches);

	public override void TouchesCancelled(NSSet touches, UIEvent? evt) => _touches.Canceled(this, touches);
}
