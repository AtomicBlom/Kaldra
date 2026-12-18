using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>A place in the keyboard's document (<see cref="IOSTextInput"/>): a UTF-16 offset into the marked text.</summary>
internal sealed class KaldraTextPosition(int offset) : UITextPosition
{
	public int Offset { get; } = offset;
}
