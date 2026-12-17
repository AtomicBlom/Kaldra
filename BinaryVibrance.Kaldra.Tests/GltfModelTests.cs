using System.Numerics;
using System.Text;

using BinaryVibrance.Kaldra.Assets;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>A plain model read through <see cref="GltfLoader"/>: the places its empty nodes name, and a material with no textures.</summary>
public class GltfModelTests
{
	// A mesh, turned a quarter about Y and moved, with an empty parented to it, and an empty with no name.
	private const string Model = """
		{
			"asset": { "version": "2.0" },
			"scene": 0,
			"scenes": [{ "nodes": [0, 2] }],
			"nodes": [
				{ "name": "Wall", "mesh": 0, "children": [1], "translation": [10, 0, 0], "rotation": [0, 0.70710678, 0, 0.70710678] },
				{ "name": "Hook", "translation": [0, 1, 2] },
				{ "translation": [5, 5, 5] }
			],
			"meshes": [{ "primitives": [{ "attributes": { "POSITION": 0 }, "material": 0 }] }],
			"materials": [{ "name": "Plain", "pbrMetallicRoughness": { "baseColorFactor": [0.25, 0.5, 0.75, 1], "roughnessFactor": 0.4, "metallicFactor": 0 }, "emissiveFactor": [0, 1, 0] }],
			"accessors": [{ "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3", "min": [0, 0, 0], "max": [1, 1, 0] }],
			"bufferViews": [{ "buffer": 0, "byteLength": 36 }],
			"buffers": [{ "byteLength": 36, "uri": "model.bin" }]
		}
		""";

	[Test]
	public void An_empty_is_a_marker_placed_where_its_parents_put_it()
	{
		var model = Load();

		// The mesh isn't a marker, and nor is a place nobody named.
		model.Primitives.Count.ShouldBe(1);
		var marker = model.Markers.ShouldHaveSingleItem();
		marker.Name.ShouldBe("Hook");
		// The parent's turn takes its +Z to +X.
		Vector3.Distance(marker.Transform.Translation, new Vector3(12, 1, 0)).ShouldBeLessThan(1e-4f);
		Vector3.Distance(Vector3.TransformNormal(Vector3.UnitZ, marker.Transform), Vector3.UnitX).ShouldBeLessThan(1e-4f);
	}

	[Test]
	public void A_material_with_no_textures_still_gives_its_name_and_colour()
	{
		var primitive = Load().Primitives.ShouldHaveSingleItem();

		primitive.Material.ShouldBeNull();
		primitive.Factors.Name.ShouldBe("Plain");
		primitive.Factors.BaseColorFactor.ShouldBe(new Vector4(0.25f, 0.5f, 0.75f, 1f));
		primitive.Factors.RoughnessFactor.ShouldBe(0.4f);
		primitive.Factors.EmissiveFactor.ShouldBe(Vector3.UnitY);
	}

	private static LoadedModel Load()
	{
		float[] corners = [0, 0, 0, 1, 0, 0, 0, 1, 0];
		var files = new Dictionary<string, byte[]>
		{
			["model.gltf"] = Encoding.UTF8.GetBytes(Model),
			["model.bin"] = [.. corners.SelectMany(BitConverter.GetBytes)],
		};
		return GltfLoader.LoadGltf(files, "model.gltf");
	}

	[Test]
	public void A_skeletons_joints_are_not_markers()
	{
		var model = GltfLoader.Load(Path.Combine(AppContext.BaseDirectory, "rigged_bar.glb"));

		model.Skeleton.ShouldNotBeNull();
		model.Markers.Select(marker => marker.Name).ShouldNotContain(name => model.Skeleton!.JointNames.Contains(name));
	}
}
