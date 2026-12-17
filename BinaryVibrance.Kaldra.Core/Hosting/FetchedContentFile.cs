namespace BinaryVibrance.Kaldra.Core.Hosting;

/// <summary>One of the files of an app's <see cref="FetchedContent"/>.</summary>
/// <param name="Path">Its path, as the app asks for it.</param>
/// <param name="Hash">Its SHA-256 hash in base64, which tells it from any other version of the file.</param>
/// <param name="Size">Its size in bytes.</param>
/// <param name="IsOnDemand">Whether it's left until the app reads it, rather than fetched before the app loads.</param>
public readonly record struct FetchedContentFile(string Path, string Hash, int Size, bool IsOnDemand);
