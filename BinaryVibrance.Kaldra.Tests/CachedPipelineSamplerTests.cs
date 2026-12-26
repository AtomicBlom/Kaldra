using System.Numerics;
using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// A pipeline a later run takes from the persistent cache samples as its own technique says, whatever that run bakes
/// first. NVIDIA's DirectX 12 driver keeps a static sampler in a compiled pipeline as its place among the static samplers
/// the process has made, so pipelines cached in one order and loaded in another read through each other's, and one loaded
/// by itself reads through none. Every filter and addressing mode reads one two-texel picture at four places that tell
/// them all apart, beside dispatches and two samplers that compare.
/// <para>
/// GPU-gated: SKIPPED when neither of the backends that keep such a cache is available.
/// </para>
/// </summary>
[NotInParallel] // one GPU engine at a time, and KaldraLog.Sink is process-wide
public class CachedPipelineSamplerTests
{
	/// <summary>Where the picture is read, one place per pixel; <c>sampler_probe_compute</c> has the same four.</summary>
	private static readonly float[] Places = [0.4f, 1.25f, 1.6f, -0.7f];

	private sealed record Probe(string Name, TechniqueDescriptor Technique, float[] Expected);

	private static readonly Probe[] Probes =
	[
		.. from address in Enum.GetValues<SamplerAddress>()
		   from linear in new[] { false, true }
		   select new Probe(
			   $"draw, {(linear ? "linear" : "nearest")}, {address}",
			   new TechniqueDescriptor("level_probe", HasVertexInput: true, LinearFilter: linear, Address: address),
			   [.. Places.Select(place => Read(place, linear, address))]),
		// Clamped only: Vulkan clamps a dispatch's inputs whatever its technique says
		.. from linear in new[] { false, true }
		   select new Probe(
			   $"dispatch, {(linear ? "linear" : "nearest")}",
			   TechniqueDescriptor.Compute("sampler_probe_compute") with { LinearFilter = linear },
			   [.. Places.Select(place => Read(place, linear, SamplerAddress.Clamp))]),
		// The ramp is 0.25 then 0.75, compared with 0.5
		new Probe("compare, LessOrEqual", new TechniqueDescriptor("compare_probe", SampleCompare: DepthCompare.LessOrEqual), [0f, 1f]),
		new Probe("compare, GreaterOrEqual", new TechniqueDescriptor("compare_probe", SampleCompare: DepthCompare.GreaterOrEqual), [1f, 0f]),
	];

	[Test]
	public void A_cached_pipeline_samples_as_its_technique_says_in_any_order()
	{
		Probes.Where(probe => !probe.Technique.IsCompute).Select(probe => string.Join(' ', probe.Expected)).ShouldBeUnique("Each sampler should read a row no other does.");

		foreach (var (backend, settings) in CachingBackends())
		{
			var file = Path.Combine(Path.GetTempPath(), $"kaldra-pipelines-{Guid.NewGuid():N}.bin");
			try
			{
				Check(backend, settings(file), Probes, "compiled");
				new FileInfo(file).Length.ShouldBeGreaterThan(0, $"{backend.Name}: the first run should leave its pipelines for the next.");
				Check(backend, settings(file), [.. Probes.Reverse()], "from the cache, in the opposite order");
				foreach (var alone in Probes.Where(probe => probe.Name is "draw, linear, MirrorRepeat" or "dispatch, linear"))
					Check(backend, settings(file), [alone], "from the cache, with no other");
			}
			finally
			{
				File.Delete(file);
			}
		}
	}

	// Bake the probes in the order given, each reading into a target of its own, and hold every one to what it should read.
	private static void Check(IRenderBackend backend, EngineSettings settings, Probe[] probes, string how)
	{
		var errors = new List<string>();
		var wrong = new List<string>();
		var previous = KaldraLog.Sink;
		KaldraLog.Sink = (level, message) =>
		{
			if (level == KaldraLogLevel.Error)
				lock (errors) errors.Add(message);
		};
		try
		{
			// Scoped so the engine is disposed inside the capture: DirectX 12 reports its debug layer's tally on teardown,
			// and both backends write their cache then.
			using var engine = backend.Create(Surface.Offscreen(4, 1), 4, 1, settings);
			engine.DefineTechnique("pattern", new TechniqueDescriptor("sampler_pattern"));
			engine.DefineTechnique("ramp", new TechniqueDescriptor("depth_ramp", DepthTest: DepthCompare.Always));
			foreach (var probe in probes)
				engine.DefineTechnique(probe.Name, probe.Technique);

			// The picture as a texture for the draws, and as a target, which a dispatch samples
			var material = engine.CreateMaterial(engine.CreateTexture(TextureData.FromRgba8(2, 1, [0, 0, 0, 255, 255, 255, 255, 255], TextureFormat.Rgba8Unorm, generateMips: false)));
			var (vertices, indices) = Quads();
			var quads = engine.CreateMesh(vertices, indices);
			var results = new ResourceHandle[probes.Length];
			engine.SetGraph(RenderGraph.Define(g =>
			{
				var pattern = g.Domain("pattern", 2, 1).Color("pattern", Format.Rgba8Unorm);
				var ramp = g.Domain("ramp", 2, 1).Depth("ramp", Format.Depth32F);
				g.Pass("pattern").Writes(pattern).Draw(ctx => ctx.FullScreen("pattern"));
				g.Pass("ramp").WritesDepth(ramp).Draw(ctx => ctx.FullScreen("ramp"));
				for (var i = 0; i < probes.Length; i++)
				{
					var (name, technique, expected) = probes[i];
					var target = g.Domain(name, expected.Length, 1).Color(name, Format.R32F);
					ResourceHandle[] sampled = [pattern], written = [target];
					if (technique.IsCompute)
						g.Compute(name).Samples(pattern).ReadWrites(target).Dispatch(ctx => ctx.Dispatch(name, (1, 1, 1), default, sampled, written));
					else if (technique.SampleCompare is not null)
						g.Pass(name).Samples(ramp).Writes(target).Draw(ctx => ctx.FullScreen(name, ramp));
					else
						g.Pass(name).Writes(target).Draw(ctx => ctx.Draw(DrawCall.Create(quads, name) with { Material = material }));
					results[i] = g.Readback(target);
				}
				g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
				g.Present(g.Backbuffer);
			}));

			for (var frame = 0; frame < 6; frame++) // a readback is a frame or two old by design
				engine.Render(new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 });

			for (var i = 0; i < probes.Length; i++)
			{
				var read = MemoryMarshal.Cast<byte, float>(engine.Read(results[i])).ToArray();
				// A linear filter's weights have eight bits
				if (read.Length != probes[i].Expected.Length || read.Zip(probes[i].Expected).Any(pair => MathF.Abs(pair.First - pair.Second) > 0.01f))
					wrong.Add($"{probes[i].Name}: read {string.Join(' ', read.Select(r => r.ToString("0.##")))}, not {string.Join(' ', probes[i].Expected.Select(e => e.ToString("0.##")))}");
			}
		}
		finally
		{
			KaldraLog.Sink = previous;
		}

		wrong.ShouldBeEmpty($"{backend.Name}: {wrong.Count} of {probes.Length} pipelines {how} read through another sampler.");
		errors.ShouldBeEmpty($"{backend.Name}: pipelines {how} should leave the validation layer silent.");
	}

	// A quad over each of the four pixels, its normal saying where to sample and its uv.x which level
	private static (Vertex[] Vertices, uint[] Indices) Quads()
	{
		var vertices = new List<Vertex>();
		var indices = new List<uint>();
		for (var i = 0; i < Places.Length; i++)
		{
			var (left, right) = ((2f * i / Places.Length) - 1f, (2f * (i + 1) / Places.Length) - 1f);
			var first = (uint)vertices.Count;
			foreach (var (x, y) in new[] { (left, -1f), (right, -1f), (right, 1f), (left, 1f) })
				vertices.Add(new Vertex(new Vector3(x, y, 0.5f), new Vector3(Places[i], 0.5f, 0f), Vector2.Zero, Vector4.UnitX));
			indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
		}
		return ([.. vertices], [.. indices]);
	}

	// What a sampler reads at u of a picture two texels wide, black then white
	private static float Read(float u, bool linear, SamplerAddress address)
	{
		if (!linear)
			return Texel((int)MathF.Floor(u * 2f), address);
		var at = (u * 2f) - 0.5f;
		var left = (int)MathF.Floor(at);
		return float.Lerp(Texel(left, address), Texel(left + 1, address), at - left);
	}

	private static float Texel(int i, SamplerAddress address) => address switch
	{
		SamplerAddress.Clamp => i >= 1 ? 1f : 0f,
		SamplerAddress.Repeat => (i & 1) == 1 ? 1f : 0f,
		SamplerAddress.MirrorRepeat => (i & 3) is 1 or 2 ? 1f : 0f,
		SamplerAddress.ClampToBorder => i == 1 ? 1f : 0f,
		SamplerAddress.MirrorClampToEdge => i is >= 1 or <= -2 ? 1f : 0f,
		_ => throw new ArgumentOutOfRangeException(nameof(address), address, "No expectation for this addressing mode."),
	};

	private static List<(IRenderBackend Backend, Func<string, EngineSettings> Settings)> CachingBackends()
	{
		var caching = new Dictionary<string, Func<string, EngineSettings>>
		{
			["Vulkan"] = file => new VulkanEngineSettings { PipelineCachePath = file },
			["DirectX12"] = file => new DirectX12EngineSettings { PipelineCachePath = file },
		};
		var available = Backends.Available.Where(backend => caching.ContainsKey(backend.Name)).Select(backend => (backend, caching[backend.Name])).ToList();
		if (available.Count == 0)
			throw new TUnit.Core.Exceptions.SkipTestException("No backend that keeps a pipeline cache is available on this box.");
		return available;
	}
}
