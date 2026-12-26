using System.Numerics;
using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// 32-bit float colour targets (<see cref="Format.Rg32F"/>, <see cref="Format.Rgba32F"/>): their size and sampling
/// class, the refusals that keep them portable (no multisample resolve, no linear filter on a device that has none),
/// and on the GPU that a target holds bit for bit what a pass wrote, and that a nearest technique samples it back
/// unchanged.
/// </summary>
[NotInParallel] // one GPU engine at a time
public class FloatTargetTests
{
	[Test]
	public void The_32_bit_float_formats_are_sized_and_classed()
	{
		Format.Rg32F.BytesPerTexel.ShouldBe(8);
		Format.Rgba32F.BytesPerTexel.ShouldBe(16);
		Format.R32F.IsFloat32.ShouldBeTrue();
		Format.Rg32F.IsFloat32.ShouldBeTrue();
		Format.Rgba32F.IsFloat32.ShouldBeTrue();
		Format.Rgba16F.IsFloat32.ShouldBeFalse();
		Format.R32Uint.IsFloat32.ShouldBeFalse();
		Format.Rg32F.IsFilterableFloat.ShouldBeFalse();
		Format.Rgba32F.IsFilterableFloat.ShouldBeFalse();
	}

	[Test]
	[Arguments(Format.Rg32F)]
	[Arguments(Format.Rgba32F)]
	public void A_multisampled_32_bit_float_target_cannot_be_sampled(Format format)
	{
		var error = Should.Throw<GraphValidationException>(() => GraphSchedule.Derive(RenderGraph.Define(g =>
		{
			var target = g.Domain("msaa", 64, 64, samples: 4).Color("target", format);
			g.Pass("draw").Writes(target);
			g.Pass("view").Samples(target).Writes(g.Backbuffer);
			g.Present(g.Backbuffer);
		})));

		error.Message.ShouldContain($"{format} has no resolve");
	}

	// A pass sampling an Rgba32F target, and a validator over it with one linear and one nearest technique.
	private static (RecordValidator Validator, ResourceHandle Sampled) LinearAndNearest(bool enabled)
	{
		ResourceHandle sampled = null!;
		var graph = RenderGraph.Define(g =>
		{
			var domain = g.Domain("world", 64, 64);
			var positions = domain.Color("positions", Format.Rgba32F);
			sampled = positions;
			g.Pass("seed").Writes(positions);
			g.Pass("p").Samples(positions).Writes(domain.Color("out", Format.Rgba8Unorm));
		});
		var registry = new TechniqueRegistry();
		registry.Register("linear", new TechniqueDescriptor("linear", LinearFilter: true), default);
		registry.Register("nearest", new TechniqueDescriptor("nearest"), default);
		var validator = new RecordValidator(enabled, registry, new DrawListStreams(), new LiveTextures());
		validator.BeginPass(graph.Passes.Single(p => p.Name == "p"));
		return (validator, sampled);
	}

	[Test]
	[Arguments(true)]
	[Arguments(false)]
	public void A_linear_technique_cannot_sample_a_32_bit_float_target_where_the_device_cannot_filter_one(bool validationEnabled)
	{
		var (validator, sampled) = LinearAndNearest(validationEnabled);
		validator.Float32Filterable = false;

		var error = Should.Throw<PassBindingException>(() => validator.FullScreen("linear", [sampled]));
		error.Message.ShouldContain("Float32Filterable");
		Should.Throw<PassBindingException>(() => validator.Dispatch("linear", [sampled], default));
		Should.NotThrow(() => validator.FullScreen("nearest", [sampled]));
		Should.NotThrow(() => validator.Dispatch("nearest", [sampled], default));
	}

	[Test]
	public void A_linear_technique_samples_a_32_bit_float_target_where_the_device_filters_one()
	{
		var (validator, sampled) = LinearAndNearest(enabled: true);
		validator.Float32Filterable = true;

		Should.NotThrow(() => validator.FullScreen("linear", [sampled]));
	}

	// ── On the GPU ───────────────────────────────────────────────────────────────────────────────────────────────────

	private const int Width = 4;

	[StructLayout(LayoutKind.Sequential)]
	private struct Texels
	{
		public Vector4 A, B, C, D;
	}

	// Values a 16-bit float would round: one ulp above 1, a value past half's range, the far ends of a float's range,
	// and decimals with no short binary form. No denormals, which a shader may flush to zero.
	private static readonly Texels Written = new()
	{
		A = new Vector4(BitConverter.Int32BitsToSingle(0x3F800001), 123456.789f, 1e-30f, -2.5e38f),
		B = new Vector4(0.1f, -1f / 3f, 16777215f, MathF.PI),
		C = new Vector4(3e38f, -1e-37f, 65519.5f, 7.0000005f),
		D = new Vector4(-0f, 1e10f, -98765.4321f, 0.3f),
	};

	private static float[] Expected(int channels)
	{
		Vector4[] texels = [Written.A, Written.B, Written.C, Written.D];
		var values = new float[Width * channels];
		for (var x = 0; x < Width; x++)
		{
			for (var c = 0; c < channels; c++)
				values[x * channels + c] = texels[x][c];
		}
		return values;
	}

	private static void ShouldBeBitExact(ReadOnlySpan<byte> read, float[] expected, string what)
	{
		var floats = MemoryMarshal.Cast<byte, float>(read);
		floats.Length.ShouldBe(expected.Length, $"{what}: texel count");
		for (var i = 0; i < expected.Length; i++)
		{
			BitConverter.SingleToInt32Bits(floats[i]).ShouldBe(BitConverter.SingleToInt32Bits(expected[i]),
				$"{what}: value {i} read {floats[i]:R}, wrote {expected[i]:R}");
		}
	}

	[Test]
	public void A_32_bit_float_target_holds_what_was_written_and_a_nearest_technique_samples_it_back()
	{
		var checkedOn = new List<string>();
		foreach (var backend in AvailableBackends())
		{
			using var engine = backend.Create(Surface.Offscreen(Width, 1), Width, 1, new EngineSettings());
			engine.DefineTechnique("float.write", new TechniqueDescriptor("float_write"));
			engine.DefineTechnique("float.copy", new TechniqueDescriptor("float_copy"));

			ConstantsHandle? texels = null;
			ResourceHandle? exact = null, pair = null, copied = null;
			engine.SetGraph(RenderGraph.Define(g =>
			{
				var domain = g.Domain("texels", Width, 1);
				var values = texels = g.Constants<Texels>("texels");
				var rgba = domain.Color("rgba", Format.Rgba32F);
				var rg = domain.Color("rg", Format.Rg32F);
				var copy = domain.Color("copy", Format.Rgba32F);
				g.Pass("write.rgba").Reads(values).Writes(rgba).Draw(ctx => ctx.FullScreen("float.write"));
				g.Pass("write.rg").Reads(values).Writes(rg).Draw(ctx => ctx.FullScreen("float.write"));
				g.Pass("copy").Samples(rgba).Writes(copy).Draw(ctx => ctx.FullScreen("float.copy", rgba));
				exact = g.Readback(rgba);
				pair = g.Readback(rg);
				copied = g.Readback(copy);
				g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
				g.Present(g.Backbuffer);
			}));
			engine.Write(texels!, Written);

			var inputs = new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 };
			for (var frame = 0; frame < 6; frame++) // a readback is a frame or two old by design
				engine.Render(inputs);

			ShouldBeBitExact(engine.Read(exact!), Expected(4), $"{backend.Name}: Rgba32F written");
			ShouldBeBitExact(engine.Read(pair!), Expected(2), $"{backend.Name}: Rg32F written");
			ShouldBeBitExact(engine.Read(copied!), Expected(4), $"{backend.Name}: Rgba32F sampled by a nearest technique");
			checkedOn.Add(backend.Name);
		}
		Console.WriteLine($"Checked: {string.Join(", ", checkedOn)}");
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
