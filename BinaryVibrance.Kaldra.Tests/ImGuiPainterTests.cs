using System.Numerics;

using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.UI.ImGui;

using ImGuiNET;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// The ImGui overlay on each backend: a rectangle ImGui puts in the top-left quarter of the display is drawn there by
/// <see cref="ImGuiPainter"/> and the <c>imgui</c> shader, and nowhere else, so the overlay renders and is the right way
/// up. GPU-gated — SKIPPED when no backend is available.
/// </summary>
[NotInParallel] // one GPU engine at a time, and ImGui's current context is process-wide
public class ImGuiPainterTests
{
	private const int W = 64, H = 64;
	private static readonly FrameInputs Inputs = new() { Time = 0, DeltaSeconds = 1.0 / 60.0 };

	[Test]
	public void A_rectangle_draws_where_ImGui_put_it()
	{
		var checkedOn = new List<string>();
		foreach (var backend in AvailableBackends())
		{
			var context = ImGui.CreateContext();
			try
			{
				ImGui.SetCurrentContext(context);
				var io = ImGui.GetIO();
				unsafe { io.NativePtr->IniFilename = null; } // no imgui.ini left in the working directory
				io.DisplaySize = new Vector2(W, H);
				io.DeltaTime = 1f / 60f;

				using var engine = backend.Create(Surface.Offscreen(W, H), W, H, new EngineSettings());
				var hud = ImGuiPainter.Create(engine);
				engine.SetGraph(RenderGraph.Define(g =>
				{
					g.Pass("hud").Writes(g.Backbuffer).Draw(ctx => hud.Draw(ctx));
					g.Present(g.Backbuffer);
				}));

				var (width, rgba) = Capture(engine, frames: 4);

				IsRed(rgba, width, W / 4, H / 4).ShouldBeTrue($"{backend.Name}: the top-left quarter, where the rectangle is, should be red.");
				IsRed(rgba, width, W / 4, 3 * H / 4).ShouldBeFalse($"{backend.Name}: the bottom-left quarter should be empty; red there means the overlay is upside down.");
				IsRed(rgba, width, 3 * W / 4, H / 4).ShouldBeFalse($"{backend.Name}: the top-right quarter should be empty.");
				checkedOn.Add(backend.Name);
			}
			finally
			{
				ImGui.DestroyContext(context);
			}
		}
		Console.WriteLine($"Checked: {string.Join(", ", checkedOn)}");
	}

	// Render frames, building ImGui's draw data before each, and capture the last.
	private static (int Width, byte[] Rgba) Capture(IEngine engine, int frames)
	{
		// The corners go to ImGui by pointer and the colour ready-packed, because AddRectFilled and GetColorU32 take ImVec2
		// and ImVec4 by value, which doesn't work on Windows on Arm: .NET passes them in floating-point registers, and
		// ImGui.NET's cimgui.dll, built with MSVC, reads them from integer ones.
		const uint red = 0xFF0000FF; // ImGui packs a colour as ABGR
		Vector2[] corners = [new(0, 0), new(W / 2, 0), new(W / 2, H / 2), new(0, H / 2)];
		var path = Path.Combine(Path.GetTempPath(), $"kaldra-imgui-painter-{Guid.NewGuid():N}.png");
		try
		{
			for (var frame = 1; frame <= frames; frame++)
			{
				ImGui.NewFrame();
				ImGui.GetForegroundDrawList().AddConvexPolyFilled(ref corners[0], corners.Length, red);
				ImGui.Render();
				if (frame == frames)
					engine.RequestCapture(path);
				engine.Render(Inputs);
			}
			var (width, _, rgba) = PngReader.Read(path);
			return (width, rgba);
		}
		finally
		{
			if (File.Exists(path))
				File.Delete(path);
		}
	}

	private static bool IsRed(byte[] rgba, int width, int x, int y)
	{
		var i = ((y * width) + x) * 4;
		return rgba[i] > 200 && rgba[i + 1] < 50 && rgba[i + 2] < 50;
	}

	private static List<IRenderBackend> AvailableBackends()
	{
		_ = new VulkanEngineSettings();
		_ = new DirectX12EngineSettings();
		if (Backends.Available.Count == 0)
			throw new TUnit.Core.Exceptions.SkipTestException("No GPU backend is available on this box (Backends.Available is empty).");
		return [.. Backends.Available];
	}
}
