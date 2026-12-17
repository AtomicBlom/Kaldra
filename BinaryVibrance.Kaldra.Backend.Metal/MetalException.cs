namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>A Metal call failed, or the backend was asked for something it cannot do.</summary>
public sealed class MetalException(string message) : Exception(message);
