namespace BinaryVibrance.Kaldra.Core.Hosting;

/// <summary>
/// Thrown when a draw or dispatch can't be recorded as it was written, whatever its technique: a procedural draw
/// (<c>Mesh</c> left null) that supplies neither a <c>VertexCount</c> nor an instance source, so there is nothing to
/// derive a vertex count from; one with both a <c>Material</c> and <c>Sampled</c>; or one that names a texture that was
/// never assigned or has been released.
/// </summary>
/// <param name="pass">The pass that was recording.</param>
/// <param name="technique">The technique the draw named.</param>
/// <param name="message">The rest of the message; the <c>Pass '…': </c> prefix is added here.</param>
public sealed class InvalidDrawCallException(string pass, string technique, string message)
	: KaldraAuthoringException($"Pass '{pass}': {message}")
{
	/// <summary>The pass that issued the draw.</summary>
	public string Pass { get; } = pass;

	/// <summary>The technique the draw named.</summary>
	public string Technique { get; } = technique;
}
