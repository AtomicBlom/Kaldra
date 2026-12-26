using System.Text.Json;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// The shape each sampler a shader declares has to be given. Reflection names it by the sampler's dimension, the part of
/// <c>Sampler2DArray</c> after "Sampler"; this turns that into the <see cref="TextureShape"/> that fits it.
/// </summary>
public static class SampledShapes
{
	/// <summary>
	/// The dimension of a sampled texture's type in a reflection sidecar, as the shader spells it: <c>2D</c>,
	/// <c>2DArray</c>, <c>3D</c>, <c>Cube</c>, or another no Kaldra texture has. Null when the sidecar doesn't say.
	/// </summary>
	/// <param name="resourceType">The parameter's <c>type</c> element.</param>
	public static string? DimensionOf(JsonElement resourceType)
	{
		const string prefix = "texture";
		if (!resourceType.TryGetProperty("baseShape", out var shape) || shape.GetString() is not { } name || !name.StartsWith(prefix, StringComparison.Ordinal))
			return null;
		return name[prefix.Length..] + (Has("multisample") ? "MS" : "") + (Has("array") ? "Array" : "");

		bool Has(string property) => resourceType.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;
	}

	/// <summary>The texture that fits a sampler of <paramref name="dimension"/>, or null when Kaldra has none.</summary>
	/// <param name="dimension">The dimension, from <see cref="DimensionOf"/>.</param>
	public static TextureShape? For(string dimension) => dimension switch
	{
		"2D" => TextureShape.Flat,
		"2DArray" => TextureShape.Array,
		"Cube" => TextureShape.Cube,
		"3D" => TextureShape.Volume,
		_ => null,
	};

	/// <summary>What a texture is, in words, for a message.</summary>
	/// <param name="texture">The texture.</param>
	public static string Describe(Texture texture) => texture.Shape switch
	{
		TextureShape.Array => $"an array of {texture.Layers} layer(s)",
		TextureShape.Cube => "a cube",
		TextureShape.Volume => $"a volume {texture.Depth} texels deep",
		_ => "a flat texture",
	};

	/// <summary>How to put right a texture bound to a sampler of another shape, for a message.</summary>
	/// <param name="shape">The shape of the texture that was bound.</param>
	public static string Remedy(TextureShape shape) =>
		$"Declare it {SamplerFor(shape)} in the shader, or bind a texture of the shape it asks for.";

	private static string SamplerFor(TextureShape shape) => shape switch
	{
		TextureShape.Flat => "Sampler2D",
		TextureShape.Array => "Sampler2DArray",
		TextureShape.Cube => "SamplerCube",
		TextureShape.Volume => "Sampler3D",
		_ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "Unknown texture shape."),
	};

	/// <summary>Refuse a technique that declares a sampler no texture could ever fill.</summary>
	/// <param name="technique">The technique being defined.</param>
	/// <param name="shape">What its shader's reflection says.</param>
	public static void CheckFillable(string technique, in TechniqueShape shape)
	{
		if (shape.Samplers.IsDefaultOrEmpty)
			return;
		foreach (var slot in shape.Samplers)
		{
			if (slot.Dimension is not { } dimension || slot.Shape is not null)
				continue;
			throw new NotSupportedException(
				$"Technique '{technique}' declares '{slot.Name}' as Sampler{dimension}, and Kaldra has no texture of that shape. " +
				"A shader samples Sampler2D, Sampler2DArray, SamplerCube or Sampler3D.");
		}
	}
}
