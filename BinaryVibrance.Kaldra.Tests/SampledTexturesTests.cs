using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// <see cref="SampledTextures"/> is one parameter that takes a list however a caller has it: spelled out in the call, or kept
/// as an array or a span of either kind of reference. Each has to arrive as the same textures in the same order.
/// </summary>
public class SampledTexturesTests
{
	private static readonly Texture Uploaded = new(7, 4, 4);

	[Test]
	public void A_list_is_the_same_however_the_caller_has_it()
	{
		var (colour, depth, _) = Handles();
		ResourceHandle[] handles = [colour, depth];
		TextureRef[] textures = [colour, depth];

		Listed(colour, depth).ShouldBe(textures);
		Listed([colour, depth]).ShouldBe(textures);
		Listed(handles).ShouldBe(textures);
		Listed((ReadOnlySpan<ResourceHandle>)handles).ShouldBe(textures);
		Listed(textures).ShouldBe(textures);
		Listed((ReadOnlySpan<TextureRef>)textures).ShouldBe(textures);
		Listed(new DrawCall { Technique = "t", Sampled = handles }.Sampled).ShouldBe(textures);
		Listed(Uploaded, colour, Uploaded).ShouldBe([Uploaded, colour, Uploaded]);
	}

	[Test]
	public void No_list_is_an_empty_one()
	{
		Listed().ShouldBeEmpty();
		Listed(default(SampledTextures)).ShouldBeEmpty();
		Listed((ResourceHandle[]?)null).ShouldBeEmpty();
		Listed((TextureRef[]?)null).ShouldBeEmpty();
		Listed(new DrawCall { Technique = "t" }.Sampled).ShouldBeEmpty();
	}

	[Test]
	public void An_unassigned_handle_names_nothing_and_a_buffer_is_refused()
	{
		var (colour, _, buffer) = Handles();
		Listed(new ResourceHandle[] { colour, null! })[1].IsEmpty.ShouldBeTrue();
		((TextureRef)(ColorHandle)null!).IsEmpty.ShouldBeTrue();

		Should.Throw<ArgumentException>(() => Listed(new ResourceHandle[] { colour, buffer })).Message.ShouldContain("'particles' is a buffer");
		Should.Throw<ArgumentException>(() => (TextureRef)buffer).Message.ShouldContain("'particles' is a buffer");
	}

	[Test]
	public void A_binding_id_tells_an_uploaded_texture_from_a_target()
	{
		var (colour, depth, _) = Handles();
		((TextureRef)Uploaded).BindingId.ShouldBe(Uploaded.Id);
		((TextureRef)colour).BindingId.ShouldBe(InspectableResource.DebugTextureBase + colour.Id);
		((TextureRef)depth).BindingId.ShouldBe(InspectableResource.DebugTextureBase + depth.Id);
		default(TextureRef).BindingId.ShouldBe(0);
	}

	// What the list walks, which is what it indexes
	private static TextureRef[] Listed(params SampledTextures textures)
	{
		var walked = new List<TextureRef>();
		foreach (var texture in textures)
		{
			texture.ShouldBe(textures[walked.Count]);
			walked.Add(texture);
		}
		walked.Count.ShouldBe(textures.Length);
		textures.IsEmpty.ShouldBe(walked.Count == 0);
		return [.. walked];
	}

	private static (ColorHandle Colour, DepthHandle Depth, StorageBufferHandle Buffer) Handles()
	{
		ColorHandle colour = null!;
		DepthHandle depth = null!;
		StorageBufferHandle buffer = null!;
		RenderGraph.Define(g =>
		{
			colour = g.Screen.Color("lit", Format.Rgba8Srgb);
			depth = g.Screen.Depth("depth", Format.Depth32F);
			buffer = g.Storage<float>("particles", 4);
			g.Pass("p").Writes(colour).WritesDepth(depth);
		});
		return (colour, depth, buffer);
	}
}
