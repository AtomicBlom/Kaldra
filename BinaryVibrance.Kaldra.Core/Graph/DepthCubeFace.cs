namespace BinaryVibrance.Kaldra.Core.Graph;

/// <summary>
/// One face of a <see cref="DepthCubeHandle"/>, as a pass's depth attachment: <c>.WritesDepth(cube.Face(f))</c> renders
/// into that face alone, through the pass's own viewport. Obtain one from <see cref="DepthCubeHandle.Face"/>.
/// </summary>
/// <param name="Cube">The cube the face belongs to.</param>
/// <param name="Face">Which face, which is also the array layer the pass renders into.</param>
public readonly record struct DepthCubeFace(DepthCubeHandle Cube, CubeFace Face);
