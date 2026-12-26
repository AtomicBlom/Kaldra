using System.Collections.Immutable;

using BinaryVibrance.Kaldra.Backend.Metal;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// Which texture a shader's sampler takes, read from what Slang wrote for each target. The same mistake has to be found by
/// the same words whichever backend is drawing, so every target's sidecar has to give the same answer. Needs no device.
/// </summary>
public class SampledShapesTests
{
	[Test]
	[Arguments("flat_quads", TextureShape.Flat, "2D")]
	[Arguments("array_quads", TextureShape.Array, "2DArray")]
	[Arguments("cube_quads", TextureShape.Cube, "Cube")]
	[Arguments("volume_quads", TextureShape.Volume, "3D")]
	public void Every_target_s_reflection_gives_a_sampler_s_shape(string shader, TextureShape shape, string dimension)
	{
		foreach (var (target, reflection) in Reflections(shader))
		{
			var sampler = ShaderBindingMap.From(reflection).SampledTextures.ShouldHaveSingleItem();
			sampler.Name.ShouldBe("pictures", target);
			sampler.Dimension.ShouldBe(dimension, target);
			sampler.Shape.ShouldBe(shape, target);
		}
	}

	[Test]
	public void A_sampler_no_texture_fits_is_refused_with_the_ones_that_can_be_used()
	{
		foreach (var (target, reflection) in Reflections("cube_array"))
		{
			var shape = new TechniqueShape(default, [], 0, 0, ShaderBindingMap.From(reflection).SampledTextures);
			var refused = Should.Throw<NotSupportedException>(() => SampledShapes.CheckFillable("sky", shape), target);
			refused.Message.ShouldContain("'sky' declares 'unfillable' as SamplerCubeArray");
			refused.Message.ShouldContain("Sampler2DArray");
		}
	}

	[Test]
	public void A_sidecar_that_names_no_shape_is_nothing_to_check()
	{
		var unnamed = new ShaderBinding("image", 0, ShaderBindingKind.SampledTexture);

		unnamed.Shape.ShouldBeNull();
		Should.NotThrow(() => SampledShapes.CheckFillable("plain", new TechniqueShape(default, [], 0, 0, [unnamed])));
		Should.NotThrow(() => SampledShapes.CheckFillable("none", new TechniqueShape(default, [], 0, 0)));
		Should.NotThrow(() => SampledShapes.CheckFillable("empty", new TechniqueShape(default, [], 0, 0, ImmutableArray<ShaderBinding>.Empty)));
	}

	// The shader's bindings as each backend that runs here reads them. DirectX 12 takes its shapes from the SPIR-V sidecar,
	// as Vulkan does, and only its registers from the DXIL one.
	private static IEnumerable<(string Target, ShaderReflection Reflection)> Reflections(string shader)
	{
		var path = Path.Combine(AppContext.BaseDirectory, "shaders", shader);
		yield return ("SPIR-V", ShaderReflection.FromBytes(File.ReadAllBytes(path + ".json"), ShaderBindingTarget.SpirV));
		yield return ("Metal", MetalBindingModel.Parse(File.ReadAllBytes(path + ".metal.json"), File.ReadAllText(path + ".metal")).Reflection);
	}
}
