using System.Numerics;

namespace BinaryVibrance.Kaldra.Core.Hosting;

/// <summary>
/// Exposes the engine's clip-space convention as a neutral matrix, so an app-side view (a
/// <c>BinaryVibrance.Kaldra.Concepts.Camera</c>) can compose it into a view-projection without naming a backend's NDC convention.
/// Kaldra's clip space is Y-up on every backend — NDC y = +1 is the top row of the target, as DirectX 12 and WebGPU define it
/// natively and Vulkan renders it through a negative-height viewport — so the matrix is identity everywhere, and an app that
/// computes <c>view * projection * ClipSpaceCorrection</c> lands in the engine's clip space on every backend. A narrow
/// capability interface (rather than passing the whole <see cref="IEngine"/>) so a camera depends only on this — and can take
/// <c>null</c> for it, meaning "no correction" (a test, or a view that never reaches the GPU).
/// </summary>
public interface IEngineClipSpace
{
	/// <summary>
	/// The clip-space fix-up to post-multiply onto a right-handed, +Y-up view-projection: identity on every backend, whose clip
	/// space puts NDC y = +1 at the top of its targets. It is the seam a backend with a different clip space would fill (a
	/// <c>diag(1,-1,1,1)</c> for one that put NDC y = −1 at the top), so compose it rather than assume identity, and a
	/// host-built projection renders upright without the host hardcoding a clip-space Y direction. Anything that maps between
	/// screen pixels and NDC — <c>Matrix4x4.TryProjectToScreen</c> and <c>TryUnprojectFromScreen</c> in
	/// <c>BinaryVibrance.Kaldra.Core.Geometry</c> — takes the same matrix, to know which way NDC Y runs.
	/// </summary>
	Matrix4x4 ClipSpaceCorrection { get; }
}
