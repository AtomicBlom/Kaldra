namespace BinaryVibrance.Kaldra.Core.Hosting;

/// <summary>
/// Thrown when a draw or dispatch contradicts the shape its technique declared or its shader reflected — a material
/// carrying the wrong texture or parameter-block size, too few or too many textures for the shader's samplers or an
/// uploaded one of another shape, a mesh handed to a technique that fabricates its own vertices, or a push that no
/// channel of the technique can carry.
/// <para>
/// The message is composed by the caller because the mismatches read differently, but they share a type so an app can
/// handle "this draw and this technique disagree" without discriminating on prose.
/// </para>
/// </summary>
/// <param name="message">The full, already-composed message.</param>
/// <param name="technique">The technique the draw named.</param>
public sealed class TechniqueMismatchException(string message, string technique) : KaldraAuthoringException(message)
{
	/// <summary>The technique whose declared or reflected shape the draw contradicted.</summary>
	public string Technique { get; } = technique;
}
