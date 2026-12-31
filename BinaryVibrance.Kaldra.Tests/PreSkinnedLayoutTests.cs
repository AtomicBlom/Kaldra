using System.Numerics;
using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// A draw of vertices that a compute pass wrote (<see cref="DrawCall.SkinnedVertices"/>) reads them as the technique's own
/// layout has them, on every backend, whatever the mesh that gives the draw its indices was laid out as.
/// </summary>
[NotInParallel] // one GPU engine at a time
public class PreSkinnedLayoutTests
{
	private const int Size = 16;

	private static readonly VertexLayout Wide = new(new VertexAttribute("CORNER", VertexFormat.Float4), new VertexAttribute("WORTH", VertexFormat.Float4));

	[StructLayout(LayoutKind.Sequential)]
	private readonly record struct WideVertex(Vector4 Corner, Vector4 Worth);

	[Test]
	public void Vertices_that_a_compute_pass_wrote_are_read_in_the_layout_of_the_technique()
	{
		Wide.Stride.ShouldNotBe(VertexLayout.MeshStandard.Stride);
		if (Backends.Available.Count == 0)
			throw new TUnit.Core.Exceptions.SkipTestException("No GPU backend is available on this box (Backends.Available is empty).");
		foreach (var backend in Backends.Available)
		{
			using var engine = backend.Create(Surface.Offscreen(Size, Size), Size, Size, new EngineSettings());
			engine.DefineTechnique("wide.corners", TechniqueDescriptor.Compute("wide_corners"));
			engine.DefineTechnique("wide.mesh", new TechniqueDescriptor("wide_mesh", HasVertexInput: true, Layout: Wide));
			// Only its indices are drawn
			var square = engine.CreateMesh(new Vertex[4], [0, 1, 2, 2, 1, 3]);

			ResourceHandle? drawn = null;
			engine.SetGraph(RenderGraph.Define(g =>
			{
				var corners = g.Buffer<WideVertex>("corners", 4);
				var worth = g.Domain("worth", Size, Size).Color("worth", Format.R32F);
				ResourceHandle[] written = [corners];
				g.Compute("write").ReadWrites(corners).Dispatch(ctx => ctx.Dispatch("wide.corners", (1, 1, 1), default, default, written));
				g.Pass("draw").ReadsVertex(corners).Writes(worth).Draw(ctx => ctx.Draw(new DrawCall { Technique = "wide.mesh", Mesh = square, SkinnedVertices = corners }));
				drawn = g.Readback(worth);
				g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
				g.Present(g.Backbuffer);
			}));
			for (var frame = 0; frame < 4; frame++)
				engine.Render(new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 });

			MemoryMarshal.Cast<byte, float>(engine.Read(drawn!)).ToArray().ShouldAllBe(worth => worth == 15f, $"{backend.Name}: the square covers the target, and each corner is worth the same");
		}
	}
}
