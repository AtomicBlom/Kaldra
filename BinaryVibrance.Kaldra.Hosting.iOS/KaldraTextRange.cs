using UIKit;

namespace BinaryVibrance.Kaldra.Hosting.iOS;

/// <summary>A stretch of the keyboard's document (<see cref="IOSTextInput"/>), between two UTF-16 offsets.</summary>
internal sealed class KaldraTextRange : UITextRange
{
	private readonly KaldraTextPosition _start;
	private readonly KaldraTextPosition _end;

	public KaldraTextRange(int start, int end)
	{
		_start = new KaldraTextPosition(Math.Min(start, end));
		_end = new KaldraTextPosition(Math.Max(start, end));
	}

	public int StartOffset => _start.Offset;

	public int EndOffset => _end.Offset;

	public override UITextPosition Start => _start;

	public override UITextPosition End => _end;

	public override bool IsEmpty => _start.Offset == _end.Offset;
}
