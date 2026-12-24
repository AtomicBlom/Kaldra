namespace BinaryVibrance.Kaldra.Input;

/// <summary>
/// One key, mouse button or pad button going down or up within a frame, in the order an <see cref="InputSnapshot"/> saw
/// them. An action bound to several controls needs that order: letting go of one before pressing another is a new press,
/// and pressing the second first is not. <see cref="Pad"/> is the pad's index, or -1 for a key or mouse button.
/// </summary>
internal readonly record struct ButtonChange(InputFamily Family, int Pad, int Code, bool Down);
