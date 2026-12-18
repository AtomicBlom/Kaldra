using System.Text;
using System.Text.Json;

using BinaryVibrance.Kaldra.Backend.Metal;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// How the Metal backend reads a technique's bindings from Slang's Metal output: textures, samplers and buffers each
/// numbered from 0, and the push block a global uniform in the GlobalParams buffer, whose index only the source gives.
/// Runs on the engine's own shaders as the build compiled them, on the test shaders held to their SPIR-V, and on
/// hand-copied output for what they do not show.
/// </summary>
public class MetalBindingModelTests
{
	[Test]
	public void The_tonemap_shader_binds_its_two_textures_and_its_push_block()
	{
		var model = Engine("tonemap");

		model.SampledTextures.ShouldBe([0, 1]);
		model.SampledSamplers.ShouldBe([0, 1]);
		model.SampledCompared.ShouldBe([false, false]);
		model.UniformBuffers.ShouldBeEmpty();
		model.PushBuffer.ShouldBe(0);
		model.PushByteSize.ShouldBe(MetalBindingModel.PushBlockSize);
	}

	[Test]
	public void A_shader_with_no_push_block_has_no_push_buffer()
	{
		var model = Engine("blit");

		model.SampledTextures.ShouldBe([0]);
		model.PushBuffer.ShouldBe(-1);
		model.PushByteSize.ShouldBe(0);
	}

	// Slang's output for a shader with a ConstantBuffer, a push block, a StructuredBuffer and a Sampler2D: GlobalParams
	// takes buffer 0 and pushes the others up, which the reflection's indices already count.
	[Test]
	public void The_push_block_takes_the_buffer_the_source_gives_and_the_others_keep_theirs()
	{
		var model = MetalBindingModel.Parse(Encoding.UTF8.GetBytes(MixedReflection), MixedSource);

		model.PushBuffer.ShouldBe(0);
		model.UniformBuffers.ShouldBe([1]);
		model.StorageBuffers.ShouldBe([2]);
		model.StorageBufferReadOnly.ShouldBe([true]);
		model.SampledTextures.ShouldBe([0]);
		model.BufferSlotsUsed.ShouldBe(3);
		model.Reflection.UniformBufferBytes.ShouldBe([64]);
	}

	// A push block holding a matrix comes out in Metal's natural layout, and Slang names its buffer for that.
	[Test]
	public void A_push_block_in_the_natural_layout_is_found_too()
	{
		var source = MixedSource.Replace("GlobalParams_0 constant*", "GlobalParams_natural_0 constant*", StringComparison.Ordinal);

		MetalBindingModel.Parse(Encoding.UTF8.GetBytes(MixedReflection), source).PushBuffer.ShouldBe(0);
	}

	[Test]
	[Arguments("depth2d")]
	[Arguments("depth2d_array")]
	[Arguments("depthcube")]
	[Arguments("depthcube_array")]
	public void A_depth_texture_of_any_shape_is_read_by_comparison(string depthType)
	{
		var source = MixedSource.Replace("texture2d<float, access::sample> tex_texture_1", $"{depthType}<float, access::sample> tex_texture_1", StringComparison.Ordinal);

		MetalBindingModel.Parse(Encoding.UTF8.GetBytes(MixedReflection), source).SampledCompared.ShouldBe([true]);
	}

	[Test]
	public void A_bare_global_uniform_is_refused()
	{
		var json = MixedReflection.Replace("""
			"userAttribs":[{"name":"KaldraPushConstant","arguments":[]}],
			""", "", StringComparison.Ordinal);

		Should.Throw<MetalException>(() => MetalBindingModel.Parse(Encoding.UTF8.GetBytes(json), MixedSource))
			.Message.ShouldContain("bare global uniform");
	}

	[Test]
	[Arguments("SV_DEPTH")]
	[Arguments("SV_DEPTHGREATEREQUAL")]
	[Arguments("SV_DEPTHLESSEQUAL")]
	public void A_depth_returned_bare_is_refused_and_one_in_a_struct_is_not(string semantic)
	{
		// Slang's reflection, the semantic upper-cased as Slang reports it, for a fragment entry returning its depth bare and
		// one returning it in a struct
		var bare = """
			{"parameters":[],"entryPoints":[{"name":"fragmentMain","stage":"fragment","result":{"semanticName":"SEMANTIC","type":{"kind":"scalar","scalarType":"float32"}}}]}
			""".Replace("SEMANTIC", semantic, StringComparison.Ordinal);
		var inStruct = """
			{"parameters":[],"entryPoints":[{"name":"fragmentMain","stage":"fragment","result":{"type":{"kind":"struct","name":"DepthOut","fields":[{"name":"depth","semanticName":"SEMANTIC","type":{"kind":"scalar","scalarType":"float32"}}]}}}]}
			""".Replace("SEMANTIC", semantic, StringComparison.Ordinal);

		Should.Throw<MetalException>(() => MetalBindingModel.Parse(Encoding.UTF8.GetBytes(bare), ""))
			.Message.ShouldContain($"returns its depth bare (': {semantic}'");
		Should.NotThrow(() => MetalBindingModel.Parse(Encoding.UTF8.GetBytes(inStruct), ""));
	}

	private static MetalBindingModel Engine(string shader)
	{
		var assembly = typeof(MetalBackend).Assembly;
		var prefix = assembly.GetName().Name + ".Shaders." + shader;
		using var source = assembly.GetManifestResourceStream(prefix + ".metal") ?? throw new InvalidOperationException($"{shader}.metal is not embedded.");
		using var json = assembly.GetManifestResourceStream(prefix + ".metal.json") ?? throw new InvalidOperationException($"{shader}.metal.json is not embedded.");
		using var reader = new StreamReader(source);
		var bytes = new byte[json.Length];
		json.ReadExactly(bytes);
		return MetalBindingModel.Parse(bytes, reader.ReadToEnd());
	}

	private const string MixedSource = """
		[[fragment]] pixelOutput_0 fragmentMain(float4 position_0 [[position]], Frame_natural_0 constant* frame_1 [[buffer(1)]], float4 device* inputs_1 [[buffer(2)]], texture2d<float, access::sample> tex_texture_1 [[texture(0)]], sampler tex_sampler_1 [[sampler(0)]], GlobalParams_0 constant* globalParams_1 [[buffer(0)]])
		""";

	private const string MixedReflection = """
		{"parameters":[
		{"name":"frame","binding":{"kind":"constantBuffer","index":1},"type":{"kind":"constantBuffer","elementType":{"kind":"struct","name":"Frame","fields":[]},"containerVarLayout":{"binding":{"kind":"constantBuffer","index":0}},"elementVarLayout":{"type":{"kind":"struct","name":"Frame","fields":[]},"binding":{"kind":"uniform","offset":0,"size":64}}}},
		{"name":"pc","userAttribs":[{"name":"KaldraPushConstant","arguments":[]}],"binding":{"kind":"uniform","offset":0,"size":16},"type":{"kind":"struct","name":"Push","fields":[]}},
		{"name":"inputs","binding":{"kind":"constantBuffer","index":2},"type":{"kind":"resource","baseShape":"structuredBuffer","resultType":{"kind":"vector","elementCount":4,"elementType":{"kind":"scalar","scalarType":"float32"}}}},
		{"name":"tex","bindings":[{"kind":"shaderResource","index":0},{"kind":"samplerState","index":0}],"type":{"kind":"resource","baseShape":"texture2D","combined":true,"resultType":{"kind":"vector","elementCount":4,"elementType":{"kind":"scalar","scalarType":"float32"}}}}
		]}
		""";

	// The engine's tests compile their own shaders to SPIR-V and to Metal (Shaders/): each should bind on Metal what it
	// binds on Vulkan, which is what the shared binding checks and every pass's resources are written against.
	[Test]
	public void Every_test_shader_binds_the_same_resources_on_Metal_as_on_Vulkan()
	{
		var mismatches = TestShaders()
			.Select(shader =>
			{
				var metal = Describe(TestShader(shader).Reflection);
				var spirv = Describe(ShaderReflection.FromBytes(File.ReadAllBytes(ShaderFile(shader, ".json")), ShaderBindingTarget.SpirV));
				return metal == spirv ? null : $"{shader}: Metal [{metal}], SPIR-V [{spirv}]";
			})
			.OfType<string>()
			.ToList();

		mismatches.ShouldBeEmpty();
	}

	[Test]
	public void Every_test_shader_reads_the_same_textures_by_comparison_on_Metal_as_on_Vulkan()
	{
		var mismatches = TestShaders()
			.Select(shader =>
			{
				var metal = TestShader(shader).ComparedCount;
				var spirv = SpirvDepthTextures.Bindings(File.ReadAllBytes(ShaderFile(shader, ".spv")), shader).Count;
				return metal == spirv ? null : $"{shader}: Metal {metal}, SPIR-V {spirv}";
			})
			.OfType<string>()
			.ToList();

		mismatches.ShouldBeEmpty();
	}

	// SamplerCubeShadow comes out as a depthcube, which is as much a comparison read as a depth2d.
	[Test]
	public void A_cube_shadow_map_is_read_by_comparison()
	{
		TestShader("cube_shadow_compute").SampledCompared.ShouldBe([true]);
		TestShader("cube_shadow_probe").SampledCompared.ShouldContain(true);
	}

	[Test]
	public void Every_test_shader_has_each_of_its_entry_points_on_Metal()
	{
		var missing = new List<string>();
		foreach (var shader in TestShaders())
		{
			var entries = MetalTechniqueTemplate.EntryPoints(File.ReadAllText(ShaderFile(shader, ".metal")));
			foreach (var (stage, name, _) in SpirvEntryPoints(shader))
			{
				var picked = MetalTechniqueTemplate.Pick(entries, stage, name, shader);
				if (!entries.Contains((stage, picked)))
					missing.Add($"{shader}: {stage} {name}");
			}
		}

		missing.ShouldBeEmpty();
	}

	[Test]
	public void A_kernel_takes_the_threadgroup_size_it_declares()
	{
		var mismatches = new List<string>();
		foreach (var shader in TestShaders())
		{
			var declared = SpirvEntryPoints(shader).Where(e => e.Stage == "kernel").Select(e => e.ThreadGroupSize).FirstOrDefault();
			if (declared is null)
				continue;
			var size = MetalTechniqueTemplate.ThreadGroupSize(File.ReadAllBytes(ShaderFile(shader, ".metal.json")), shader);
			int[] metal = [(int)size.Width, (int)size.Height, (int)size.Depth];
			if (!metal.SequenceEqual(declared))
				mismatches.Add($"{shader}: Metal [{string.Join(", ", metal)}], SPIR-V [{string.Join(", ", declared)}]");
		}

		mismatches.ShouldBeEmpty();
	}

	// A vertex stage's [[attribute(n)]] numbers are the [[vk::location(n)]] its author gave each input, which
	// VertexInputMap matches to the technique's stream attributes as the other backends do.
	[Test]
	public void Every_test_shader_keeps_its_vertex_input_locations_on_Metal()
	{
		var mismatches = new List<string>();
		foreach (var shader in TestShaders())
		{
			var source = File.ReadAllText(ShaderFile(shader, ".metal"));
			var entries = MetalTechniqueTemplate.EntryPoints(source);
			foreach (var (_, name, _) in SpirvEntryPoints(shader).Where(e => e.Stage == "vertex"))
			{
				var attributes = MetalTechniqueTemplate.StageInAttributes(source, MetalTechniqueTemplate.Pick(entries, "vertex", name, shader));
				var declared = VertexInputMap.Declared(File.ReadAllBytes(ShaderFile(shader, ".json")));
				var declaredOnMetal = VertexInputMap.Declared(File.ReadAllBytes(ShaderFile(shader, ".metal.json")));
				if (!attributes.SequenceEqual(declared) || !declaredOnMetal.SequenceEqual(declared))
					mismatches.Add($"{shader}: Metal [{string.Join(", ", attributes)}], its sidecar [{string.Join(", ", declaredOnMetal)}], SPIR-V [{string.Join(", ", declared)}]");
			}
		}

		mismatches.ShouldBeEmpty();
	}

	private static string ShaderDirectory => Path.Combine(AppContext.BaseDirectory, "shaders");

	private static string ShaderFile(string shader, string extension) => Path.Combine(ShaderDirectory, shader + extension);

	// Every test shader the build compiled to Metal.
	private static List<string> TestShaders()
	{
		var shaders = Directory.EnumerateFiles(ShaderDirectory, "*.metal.json")
			.Select(path => Path.GetFileName(path)[..^".metal.json".Length])
			.Order(StringComparer.Ordinal)
			.ToList();
		shaders.ShouldNotBeEmpty();
		return shaders;
	}

	private static MetalBindingModel TestShader(string shader) =>
		MetalBindingModel.Parse(File.ReadAllBytes(ShaderFile(shader, ".metal.json")), File.ReadAllText(ShaderFile(shader, ".metal")));

	// Each binding's kind and name, in the order a pass supplies them.
	private static string Describe(ShaderReflection reflection) => string.Join(", ", reflection.Bindings.Select(b => $"{b.Kind} {b.Name}"));

	// The entry points the SPIR-V sidecar names, with Metal's word for each stage, and a kernel's threadgroup size.
	private static List<(string Stage, string Name, int[]? ThreadGroupSize)> SpirvEntryPoints(string shader)
	{
		using var doc = JsonDocument.Parse(File.ReadAllBytes(ShaderFile(shader, ".json")));
		var entries = new List<(string, string, int[]?)>();
		if (!doc.RootElement.TryGetProperty("entryPoints", out var entryPoints))
			return entries;
		foreach (var entry in entryPoints.EnumerateArray())
		{
			var stage = entry.GetProperty("stage").GetString() switch
			{
				"vertex" => "vertex",
				"fragment" => "fragment",
				"compute" => "kernel",
				var other => throw new InvalidOperationException($"{shader} has a {other} entry point, which Kaldra has no stage for."),
			};
			int[]? size = entry.TryGetProperty("threadGroupSize", out var group) ? [.. group.EnumerateArray().Select(n => n.GetInt32())] : null;
			entries.Add((stage, entry.GetProperty("name").GetString()!, size));
		}
		return entries;
	}
}
