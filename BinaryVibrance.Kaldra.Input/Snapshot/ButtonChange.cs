namespace BinaryVibrance.Kaldra.Input;

/// <summary>
/// One key, mouse button or pad button going down or up within a frame, in the order an <see cref="InputSnapshot"/> saw
/// them. An action bound to several controls needs that order: letting go of one before pressing another is a new press,
/// and pressing the second first is not. <see cref="Pad"/> is the pad's index (unused for a key or mouse button); the pad
/// last used has changes of its own under <see cref="Input.Pad.Last"/>, beside those of the pad it is.
/// </summary>
internal readonly record struct ButtonChange(InputFamily Family, int Pad, int Code, bool Down);
