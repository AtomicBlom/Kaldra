using System.Numerics;
using System.Runtime.InteropServices;

using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// Array, cube and volume textures on the GPU. What goes wrong with them mostly looks like something: a layer in another's
/// place, a slice filtered with its neighbour when it is a tile or not filtered when it is fog, a mip level of the wrong
/// layer in the distance. So these draw every image of a texture at every level, texel for pixel, and hold the frame to the
/// texels the CPU has for it. Whatever is drawn, the validation layers must have nothing to say.
/// GPU-gated — SKIPPED when no backend is available. WebGPU runs none of this, since it needs a browser.
/// </summary>
[NotInParallel] // one GPU engine at a time, and KaldraLog.Sink is process-wide
public class ShapedTextureTests
{
	private const int W = 64, H = 64;

	// Written to the target and read back through the same curve, a texel arrives as the byte it was
	private const TextureFormat Exact = TextureFormat.Rgba8Srgb;

	/// <summary>Every shape with a mip chain, with sides that are neither equal nor powers of two where the shape allows it.</summary>
	private static readonly TextureDescriptor[] Mipped =
	[
		TextureDescriptor.Flat(12, 6, Exact, mips: true),
		TextureDescriptor.Array(12, 6, 5, Exact, mips: true),
		TextureDescriptor.Cube(8, Exact, mips: true),
		TextureDescriptor.Volume(12, 6, 5, Exact, mips: true),
	];

	[Test]
	public void Every_image_lands_in_its_place_at_every_level()
	{
		ForEachBackend((scene, name) =>
		{
			foreach (var descriptor in Mipped)
			{
				var data = Pictured(descriptor);
				ShouldShow(scene, scene.Engine.CreateTexture(data), data, $"{name}: {descriptor}, created whole");
			}
		});
	}

	[Test]
	public void A_texture_filled_an_image_at_a_time_is_the_one_created_whole()
	{
		ForEachBackend((scene, name) =>
		{
			foreach (var descriptor in Mipped)
			{
				var data = Pictured(descriptor);
				var texture = scene.Engine.CreateTexture(descriptor);

				// Last image first, with something else in it to begin with and frames in flight that sample the texture. A
				// volume is one image as deep as it is, since its smaller levels are made of all of it.
				for (var layer = descriptor.Layers - 1; layer >= 0; layer--)
				{
					var largest = data.Levels[layer * descriptor.MipLevels].Pixels;
					var region = new TextureRegion(0, 0, descriptor.Width, descriptor.Height, Z: layer, descriptor.Depth);
					scene.Engine.UpdateTexture(texture, region, new byte[largest.Length]);
					Show(scene, texture, descriptor);
					scene.Render(frames: 1);
					scene.Engine.UpdateTexture(texture, region, largest);
				}
				ShouldShow(scene, texture, data, $"{name}: {descriptor}, filled in place");
			}
		});
	}

	[Test]
	public void A_blank_texture_is_clear_at_every_level()
	{
		ForEachBackend((scene, name) =>
		{
			var red = scene.Engine.CreateTexture(TextureData.FromRgba8(1, 1, [255, 0, 0, 255], Exact));
			foreach (var descriptor in Mipped)
			{
				var places = Places(descriptor);
				scene.Clear();
				scene.Add("Flat", red, [new Quad(0, 0, W, H)]);
				scene.Add($"{descriptor.Shape}", scene.Engine.CreateTexture(descriptor), [.. places.Select(p => p.Quad)]);
				var frame = scene.Capture();
				foreach (var (quad, mip, image) in places)
					frame.ShouldBeNear(quad.Left, quad.Top, (0, 0, 0), 0, $"{name}: a blank {descriptor}, image {image} of level {mip}");
				frame.ShouldBeNear(W - 1, H - 1, (255, 0, 0), 0, $"{name}: what is behind it");
			}
		});
	}

	[Test]
	public void A_layer_draws_as_a_texture_of_its_own_would()
	{
		// The whole promise of an array: filtered, repeated and seen from far away, a layer has nothing in it of the layers
		// beside it. A sheet fails every part of this. Neighbours as unlike as they can be, so a trace of one shows.
		const int side = 8, layers = 4;
		var random = new Random(1);
		var pictures = Enumerable.Range(0, layers).Select(layer =>
		{
			var texels = new byte[side * side * 4];
			random.NextBytes(texels);
			for (var i = 0; i < texels.Length; i++)
				texels[i] = (byte)(i % 4 == 3 ? 255 : layer % 2 == 0 ? texels[i] / 4 : 255 - texels[i] / 4);
			return TextureData.FromRgba8(side, side, texels, Exact);
		}).ToArray();

		// Bigger than it is and repeated part of the way; and smaller, many times over, at a level the GPU picks
		Quad[] quads = [new Quad(0, 0, 32, 32, uvs: new(-0.25f, -0.25f, 1.6f, 1.6f), level: -1), new Quad(34, 0, 60, 26, uvs: new(0, 0, 9, 9), level: -1)];

		ForEachBackend((scene, name) =>
		{
			var array = scene.Engine.CreateTexture(TextureData.FromLayers(pictures));
			for (var layer = 0; layer < layers; layer++)
			{
				scene.Clear();
				scene.Add("Flat, smooth", scene.Engine.CreateTexture(pictures[layer]), quads);
				var alone = scene.Capture();

				scene.Clear();
				scene.Add("Array, smooth", array, [.. quads.Select(quad => quad with { Picture = (uint)layer })]);
				var inArray = scene.Capture();

				alone.Pixels.Distinct().Count().ShouldBeGreaterThan(50, $"{name}: layer {layer} should show a picture to compare");
				for (var y = 0; y < H; y++)
				{
					for (var x = 0; x < W; x++)
						inArray.ShouldBeNear(x, y, alone.At(x, y), 1, $"{name}: layer {layer}, against the same picture as a flat texture");
				}
			}
		});
	}

	[Test]
	public void A_volume_is_filtered_between_its_slices_and_an_array_is_not()
	{
		// Two images, black and white. Half way between them is grey in a volume, and is not a place in an array.
		byte[] texels = [0, 0, 0, 255, 255, 255, 255, 255];
		const byte half = 188; // 0.5, as sRGB stores it

		ForEachBackend((scene, name) =>
		{
			var volume = scene.Engine.CreateTexture(TextureData.FromVolume(1, 1, 2, texels, TextureFormat.Rgba8Unorm));
			var array = scene.Engine.CreateTexture(TextureDescriptor.Array(1, 1, 2, TextureFormat.Rgba8Unorm));
			scene.Engine.UpdateTexture(array, 0, texels.AsSpan(0, 4));
			scene.Engine.UpdateTexture(array, 1, texels.AsSpan(4, 4));

			scene.Add("Volume, smooth", volume, [new Quad(0, 0, 8, 8, depth: 0.25f), new Quad(8, 0, 16, 8, depth: 0.5f), new Quad(16, 0, 24, 8, depth: 0.75f)]);
			scene.Add("Volume", volume, [new Quad(0, 8, 8, 16, depth: 0.45f), new Quad(8, 8, 16, 16, depth: 0.55f)]);
			scene.Add("Array, smooth", array, [new Quad(0, 16, 8, 24, picture: 0), new Quad(8, 16, 16, 24, picture: 1), new Quad(16, 16, 24, 24, picture: 7)]);
			var frame = scene.Capture();

			frame.ShouldBeNear(4, 4, (0, 0, 0), 2, $"{name}: the middle of the first slice");
			frame.ShouldBeNear(12, 4, (half, half, half), 2, $"{name}: half way between the slices");
			frame.ShouldBeNear(20, 4, (255, 255, 255), 2, $"{name}: the middle of the second slice");
			frame.ShouldBeNear(4, 12, (0, 0, 0), 0, $"{name}: the nearest slice, just before half way");
			frame.ShouldBeNear(12, 12, (255, 255, 255), 0, $"{name}: the nearest slice, just past half way");
			frame.ShouldBeNear(4, 20, (0, 0, 0), 0, $"{name}: the first layer");
			frame.ShouldBeNear(12, 20, (255, 255, 255), 0, $"{name}: the second layer");
			frame.ShouldBeNear(20, 20, (255, 255, 255), 0, $"{name}: a layer past the last is the last");
		});
	}

	[Test]
	public void A_region_written_leaves_every_other_texel_alone()
	{
		TextureDescriptor[] shapes =
		[
			TextureDescriptor.Array(16, 14, 4, Exact), TextureDescriptor.Volume(16, 14, 4, Exact), TextureDescriptor.Cube(10, Exact),
		];
		// Odd sizes and corners, one image and several, the last image and one texel of it, and two that overlap
		TextureRegion[] regions = [new(3, 2, 5, 7, Z: 2), new(1, 0, 4, 9, Z: 1, Depth: 2), new(9, 9, 1, 1, Z: 3), new(2, 1, 7, 3, Z: 0, Depth: 4)];

		ForEachBackend((scene, name) =>
		{
			foreach (var descriptor in shapes)
			{
				var data = Pictured(descriptor);
				var expected = data.Levels.SelectMany(level => level.Pixels).ToArray();
				var texture = scene.Engine.CreateTexture(data);
				Show(scene, texture, descriptor);
				for (var i = 0; i < regions.Length; i++)
				{
					var region = regions[i];
					var texels = new byte[region.Width * region.Height * region.Depth * 4];
					for (var t = 0; t < texels.Length; t++)
						texels[t] = (byte)(t % 4 == 3 ? 255 : 255 - (t * 7 + i * 40) % 200);
					scene.Engine.UpdateTexture(texture, region, texels);

					// The same write, to the copy the frame is held to
					for (var t = 0; t < texels.Length; t++)
					{
						var (z, inImage) = Math.DivRem(t / 4, region.Width * region.Height);
						var (y, x) = Math.DivRem(inImage, region.Width);
						expected[((((region.Z + z) * descriptor.Height + region.Y + y) * descriptor.Width) + region.X + x) * 4 + t % 4] = texels[t];
					}
					if (i % 2 == 0)
						scene.Render(frames: 1);
				}
				ShouldShow(scene, texture, descriptor, expected, $"{name}: {descriptor}, after regions of it were written");
			}
		});
	}

	[Test]
	public void Images_bigger_than_a_staging_block_arrive_whole()
	{
		// Each image goes in several pieces, and all of them are more than one block holds
		const int width = 2048, height = 1200, images = 3;
		(width * height * 4).ShouldBeGreaterThan(StagingBlocks<int>.BlockBytes);

		var texels = new byte[width * height * images * 4];
		for (var i = 0; i < texels.Length / 4; i++)
		{
			var (r, g, b) = ColourOf(i % width, i / width % height, i / width / height);
			(texels[i * 4], texels[i * 4 + 1], texels[i * 4 + 2], texels[i * 4 + 3]) = (r, g, b, 255);
		}
		static (byte, byte, byte) ColourOf(int x, int y, int z) => ((byte)(y & 255), (byte)((y >> 8) * 50), (byte)(z * 80 + x * 70 / width));

		ForEachBackend((scene, name) =>
		{
			foreach (var descriptor in (TextureDescriptor[])[TextureDescriptor.Array(width, height, images, Exact), TextureDescriptor.Volume(width, height, images, Exact)])
			{
				var isVolume = descriptor.Shape == TextureShape.Volume;
				var filled = scene.Engine.CreateTexture(descriptor);
				scene.Engine.UpdateTexture(filled, texels);
				var whole = scene.Engine.CreateTexture(isVolume
					? TextureData.FromVolume(width, height, images, texels, Exact)
					: TextureData.FromLayers([.. Enumerable.Range(0, images).Select(z => TextureData.FromRgba8(width, height, texels.AsSpan(z * width * height * 4, width * height * 4), Exact, generateMips: false))]));

				foreach (var (texture, how) in (ReadOnlySpan<(Texture, string)>)[(filled, "written at once"), (whole, "created whole")])
				{
					scene.Clear();
					scene.Add($"{descriptor.Shape}", texture, [.. Enumerable.Range(0, images).Select(z => new Quad(z * 20, 0, z * 20 + 20, H, picture: z, depth: (z + 0.5f) / images))]);
					var frame = scene.Capture();
					for (var y = 0; y < H; y++)
					{
						for (var x = 0; x < images * 20; x++)
						{
							var expected = ColourOf((int)((x % 20 + 0.5f) * width / 20), (int)((y + 0.5f) * height / H), x / 20);
							frame.ShouldBeNear(x, y, expected, 1, $"{name}: {descriptor}, {how}");
						}
					}
				}
				scene.Engine.WaitIdle();
			}
		});
	}

	[Test]
	public void A_texture_of_another_shape_than_the_shader_samples_is_refused()
	{
		ForEachBackend((scene, name) =>
		{
			// The array has six layers of a square, which is all a cube is made of, and is still not one
			var textures = new Dictionary<TextureShape, Texture>
			{
				[TextureShape.Flat] = scene.Engine.CreateTexture(TextureDescriptor.Flat(4, 4, Exact)),
				[TextureShape.Array] = scene.Engine.CreateTexture(TextureDescriptor.Array(4, 4, 6, Exact)),
				[TextureShape.Cube] = scene.Engine.CreateTexture(TextureDescriptor.Cube(4, Exact)),
				[TextureShape.Volume] = scene.Engine.CreateTexture(TextureDescriptor.Volume(4, 4, 6, Exact)),
			};
			foreach (var (sampled, _) in textures)
			{
				foreach (var (bound, texture) in textures)
				{
					if (bound == sampled)
					{
						Should.NotThrow(() => scene.Engine.CreateMaterial($"{sampled}", texture), $"{name}: {bound} for a shader that samples {sampled}");
						continue;
					}

					var refused = Should.Throw<TechniqueMismatchException>(() => scene.Engine.CreateMaterial($"{sampled}", texture), $"{name}: {bound} for a shader that samples {sampled}");
					refused.Message.ShouldContain($"'{sampled}'", customMessage: name);
					refused.Message.ShouldContain("'pictures'", customMessage: name);
					refused.Message.ShouldContain(SampledShapes.Describe(texture), customMessage: name);

					// A material made for no technique in particular is held to the one that first draws it
					scene.Clear();
					scene.Add($"{sampled}", scene.Engine.CreateMaterial(texture), [new Quad(0, 0, W, H)]);
					Should.Throw<Exception>(() => scene.Render(frames: 1), $"{name}: drawing {bound} with a shader that samples {sampled}")
						.ToString().ShouldContain("'pictures'", customMessage: name);
				}
			}
			scene.Clear();
		});
	}

	[Test]
	public void A_technique_whose_sampler_no_texture_fits_is_refused()
	{
		ForEachBackend((scene, name) =>
			Should.Throw<NotSupportedException>(() => scene.Engine.DefineTechnique("cube array", new TechniqueDescriptor("cube_array")), name)
				.Message.ShouldContain("'unfillable' as SamplerCubeArray", customMessage: name));
	}

	[Test]
	public void The_limits_reported_are_the_device_s_own()
	{
		ForEachBackend((scene, name) =>
		{
			var device = scene.Engine.Capabilities;
			(device.MaxTextureSize, device.MaxTextureLayers, device.MaxVolumeSize).ShouldSatisfyAllConditions(
				limits => limits.MaxTextureSize.ShouldBeGreaterThanOrEqualTo(8192, name),
				limits => limits.MaxTextureLayers.ShouldBeGreaterThanOrEqualTo(256, name),
				limits => limits.MaxVolumeSize.ShouldBeGreaterThanOrEqualTo(2048, name));

			// Up to each limit a texture is made, and its far end is there to be written and drawn
			(string Capability, TextureDescriptor AtLimit, TextureDescriptor Past, TextureRegion Last)[] cases =
			[
				(nameof(device.MaxTextureSize), TextureDescriptor.Flat(device.MaxTextureSize, 1, Exact), TextureDescriptor.Flat(1, device.MaxTextureSize + 1, Exact), new(device.MaxTextureSize - 1, 0, 1, 1)),
				(nameof(device.MaxTextureLayers), TextureDescriptor.Array(1, 1, device.MaxTextureLayers, Exact), TextureDescriptor.Array(1, 1, device.MaxTextureLayers + 1, Exact), new(0, 0, 1, 1, Z: device.MaxTextureLayers - 1)),
				(nameof(device.MaxVolumeSize), TextureDescriptor.Volume(1, 1, device.MaxVolumeSize, Exact), TextureDescriptor.Volume(1, 1, device.MaxVolumeSize + 1, Exact), new(0, 0, 1, 1, Z: device.MaxVolumeSize - 1)),
			];
			foreach (var (capability, atLimit, past, last) in cases)
			{
				var texture = scene.Engine.CreateTexture(atLimit);
				scene.Engine.UpdateTexture(texture, last, [10, 200, 30, 255]);
				scene.Clear();
				scene.Add($"{atLimit.Shape}", texture, [new Quad(0, 0, W, H, uvs: new(1, 1, 1, 1), picture: last.Z, depth: 1)]);
				scene.Capture().ShouldBeNear(0, 0, (10, 200, 30), 1, $"{name}: the last texel of {atLimit}");

				Should.Throw<NotSupportedException>(() => scene.Engine.CreateTexture(past), $"{name}: {past}")
					.Message.ShouldContain(capability, customMessage: name);
			}
		});
	}

	[Test]
	public void Updates_outside_the_texture_or_of_part_of_a_mipped_image_are_refused()
	{
		ForEachBackend((scene, name) =>
		{
			var engine = scene.Engine;
			var array = engine.CreateTexture(TextureDescriptor.Array(4, 4, 3, Exact));
			var volume = engine.CreateTexture(TextureDescriptor.Volume(4, 4, 3, Exact));
			foreach (var texture in (ReadOnlySpan<Texture>)[array, volume])
			{
				foreach (var region in (ReadOnlySpan<TextureRegion>)[new(0, 0, 4, 4, Z: 3), new(0, 0, 4, 4, Z: -1), new(0, 0, 4, 4, Z: 2, Depth: 2), new(0, 0, 4, 4, Depth: 0), new(0, 0, 4, 4, Z: 1, Depth: int.MaxValue)])
					Should.Throw<ArgumentOutOfRangeException>(() => engine.UpdateTexture(texture, region, new byte[64]), $"{name}: {region} of {texture}").Message.ShouldContain("0 to 2", customMessage: name);
			}
			Should.Throw<ArgumentOutOfRangeException>(() => engine.UpdateTexture(array, layer: 3, new byte[64]), name);

			var mipped = engine.CreateTexture(TextureDescriptor.Array(4, 4, 3, Exact, mips: true));
			Should.NotThrow(() => engine.UpdateTexture(mipped, new TextureRegion(0, 0, 4, 4, Z: 1, Depth: 2), new byte[128]), name);
			Should.Throw<InvalidOperationException>(() => engine.UpdateTexture(mipped, new TextureRegion(0, 0, 4, 3, Z: 1), new byte[48]), name)
				.Message.ShouldContain("whole layers", customMessage: name);
			var fog = engine.CreateTexture(TextureDescriptor.Volume(4, 4, 3, Exact, mips: true));
			Should.Throw<InvalidOperationException>(() => engine.UpdateTexture(fog, new TextureRegion(0, 0, 4, 4, Z: 1), new byte[64]), name)
				.Message.ShouldContain("all of it", customMessage: name);
		});
	}

	[Test]
	public void Textures_updated_every_frame_allocate_nothing()
	{
		const int warmupFrames = 20, measuredFrames = 30;
		ForEachBackend((scene, name) =>
		{
			var tiles = scene.Engine.CreateTexture(TextureDescriptor.Array(64, 64, 8, Exact, mips: true));
			var sky = scene.Engine.CreateTexture(TextureDescriptor.Cube(32, Exact, mips: true));
			var fog = scene.Engine.CreateTexture(TextureDescriptor.Volume(32, 32, 16, Exact));
			scene.Add("Array, smooth", tiles, [new Quad(0, 0, 16, 16)]);
			scene.Add("Cube, smooth", sky, [new Quad(16, 0, 32, 16)]);
			scene.Add("Volume, smooth", fog, [new Quad(32, 0, 48, 16)]);
			var texels = new byte[64 * 64 * 4];

			var frame = 0;
			void Frame()
			{
				texels[0] = (byte)frame++;
				scene.Engine.UpdateTexture(tiles, frame % 8, texels);
				scene.Engine.UpdateTexture(sky, new TextureRegion(0, 0, 32, 32, Z: frame % 5, Depth: 2), texels.AsSpan(0, 32 * 32 * 2 * 4));
				scene.Engine.UpdateTexture(fog, new TextureRegion(4, 4, 8, 8, Z: frame % 10, Depth: 6), texels.AsSpan(0, 8 * 8 * 6 * 4));
				scene.Render(frames: 1);
			}

			for (var i = 0; i < warmupFrames; i++)
				Frame();
			Allocations.ShouldAllocateNothing(() =>
			{
				for (var i = 0; i < measuredFrames; i++)
					Frame();
			}, $"{name}: a layer, two faces and a box of a volume written every frame.");
		});
	}

	/// <summary>Run <paramref name="test"/> on each backend, and hold its validation layer to silence, teardown included.</summary>
	private static void ForEachBackend(Action<Scene, string> test)
	{
		if (Backends.Available.Count == 0)
			throw new TUnit.Core.Exceptions.SkipTestException("No GPU backend is available on this box (Backends.Available is empty).");
		foreach (var backend in Backends.Available)
		{
			var errors = new List<string>();
			var previous = KaldraLog.Sink;
			KaldraLog.Sink = (level, message) =>
			{
				if (level == KaldraLogLevel.Error)
					lock (errors) errors.Add(message);
			};
			try
			{
				using var scene = new Scene(backend);
				test(scene, backend.Name);
			}
			finally
			{
				KaldraLog.Sink = previous;
			}
			errors.ShouldBeEmpty($"{backend.Name}: the validation layer should have nothing to say.");
		}
	}

	// A texture whose every texel says where it is, with the levels the engine should make of it
	private static TextureData Pictured(TextureDescriptor descriptor)
	{
		var images = Enumerable.Range(0, descriptor.Layers * descriptor.Depth).Select(image =>
		{
			var texels = new byte[descriptor.Width * descriptor.Height * 4];
			for (var i = 0; i < texels.Length / 4; i++)
			{
				var (y, x) = Math.DivRem(i, descriptor.Width);
				(texels[i * 4], texels[i * 4 + 1], texels[i * 4 + 2], texels[i * 4 + 3]) = ((byte)(20 + x * 19), (byte)(10 + y * 17), (byte)(30 + image * 40), 255);
			}
			return texels;
		}).ToArray();
		var all = images.SelectMany(image => image).ToArray();
		var mips = descriptor.MipLevels > 1;
		return descriptor.Shape switch
		{
			TextureShape.Flat => TextureData.FromRgba8(descriptor.Width, descriptor.Height, all, descriptor.Format, mips),
			TextureShape.Array => TextureData.FromLayers([.. images.Select(image => TextureData.FromRgba8(descriptor.Width, descriptor.Height, image, descriptor.Format, mips))]),
			TextureShape.Cube => TextureData.FromCubeFaces(descriptor.Width, all, descriptor.Format, mips),
			TextureShape.Volume => TextureData.FromVolume(descriptor.Width, descriptor.Height, descriptor.Depth, all, descriptor.Format, mips),
			_ => throw new ArgumentOutOfRangeException(nameof(descriptor)),
		};
	}

	// A quad for each image of each level, a pixel to a texel: a row of images to a level
	private static List<(Quad Quad, int Mip, int Image)> Places(TextureDescriptor descriptor)
	{
		var places = new List<(Quad, int, int)>();
		var top = 0;
		for (var mip = 0; mip < descriptor.MipLevels; mip++)
		{
			var (width, height, depth) = descriptor.SizeAt(mip);
			for (var image = 0; image < depth * descriptor.Layers; image++)
				places.Add((new Quad(image * width, top, (image + 1) * width, top + height, picture: image, depth: (image + 0.5f) / depth, level: mip), mip, image));
			top += height;
		}
		return places;
	}

	private static void Show(Scene scene, Texture texture, TextureDescriptor descriptor)
	{
		scene.Clear();
		scene.Add($"{descriptor.Shape}", texture, [.. Places(descriptor).Select(place => place.Quad)]);
	}

	private static void ShouldShow(Scene scene, Texture texture, TextureData data, string what) =>
		ShouldShow(scene, texture, data.Descriptor, (mip, image) =>
		{
			// A volume's slices are all in the one level; every other shape has a level for each image
			var isVolume = data.Descriptor.Shape == TextureShape.Volume;
			var level = data.Levels[(isVolume ? 0 : image * data.Descriptor.MipLevels) + mip];
			var bytes = level.Width * level.Height * 4;
			return level.Pixels.AsMemory(isVolume ? image * bytes : 0, bytes);
		}, what);

	private static void ShouldShow(Scene scene, Texture texture, TextureDescriptor descriptor, byte[] images, string what)
	{
		var bytes = descriptor.Width * descriptor.Height * 4;
		ShouldShow(scene, texture, descriptor, (_, image) => images.AsMemory(image * bytes, bytes), what);
	}

	private static void ShouldShow(Scene scene, Texture texture, TextureDescriptor descriptor, Func<int, int, ReadOnlyMemory<byte>> expected, string what)
	{
		Show(scene, texture, descriptor);
		var frame = scene.Capture();
		foreach (var (quad, mip, image) in Places(descriptor))
		{
			var texels = expected(mip, image).Span;
			var (width, height, _) = descriptor.SizeAt(mip);
			for (var y = 0; y < height; y++)
			{
				for (var x = 0; x < width; x++)
				{
					var i = (y * width + x) * 4;
					frame.ShouldBeNear(quad.Left + x, quad.Top + y, (texels[i], texels[i + 1], texels[i + 2]), 1, $"{what}: texel ({x}, {y}) of image {image}, level {mip}");
				}
			}
		}
	}

	// The instance texture_quads.module.slang reads
	[StructLayout(LayoutKind.Sequential)]
	private record struct Quad
	{
		public Vector4 Rect;
		public Vector4 Uvs;
		public uint Picture;
		public Vector2 Look;

		public static VertexLayout Layout { get; } = new(VertexInputRate.PerInstance, binding: 1,
			new VertexAttribute("RECT", VertexFormat.Float4), new VertexAttribute("UVS", VertexFormat.Float4),
			new VertexAttribute("PICTURE", VertexFormat.UInt), new VertexAttribute("LOOK", VertexFormat.Float2));

		// Pixels of the target; a level below 0 is the one the quad's size asks for
		public Quad(int left, int top, int right, int bottom, Vector4? uvs = null, int picture = 0, float depth = 0, int level = 0)
		{
			Rect = new Vector4(left, top, right, bottom) / W;
			Uvs = uvs ?? new Vector4(0, 0, 1, 1);
			Picture = (uint)picture;
			Look = new Vector2(depth, level);
		}

		public readonly int Left => (int)(Rect.X * W);
		public readonly int Top => (int)(Rect.Y * W);
	}

	private sealed class Frame(byte[] rgba)
	{
		public IEnumerable<(byte, byte, byte)> Pixels => Enumerable.Range(0, W * H).Select(i => At(i % W, i / W));

		public (byte R, byte G, byte B) At(int x, int y)
		{
			var i = (y * W + x) * 4;
			return (rgba[i], rgba[i + 1], rgba[i + 2]);
		}

		public void ShouldBeNear(int x, int y, (byte R, byte G, byte B) expected, int within, string what)
		{
			var shown = At(x, y);
			if (Math.Abs(shown.R - expected.R) > within || Math.Abs(shown.G - expected.G) > within || Math.Abs(shown.B - expected.B) > within)
				throw new ShouldAssertException($"{what}: pixel ({x}, {y}) shows {shown}, not {expected}.");
		}
	}

	// An offscreen engine whose one pass draws whatever quads were added, with a technique for each shape: named for the
	// shape, sampling the nearest texel; and the same, smooth, filtered and repeating.
	private sealed class Scene : IDisposable
	{
		private static readonly VertexLayout Corner = new(new VertexAttribute("CORNER", VertexFormat.Float2));

		private readonly List<(string Technique, Material Material, Quad[] Quads)> _draws = [];
		private readonly Mesh _square;

		public IEngine Engine { get; }

		public Scene(IRenderBackend backend)
		{
			// Baked afresh: a DirectX 12 pipeline some drivers load from the cache samples as another does that differs only in
			// its sampler, and every shape here has two techniques like that
			Engine = backend.Create(Surface.Offscreen(W, H), W, H, new EngineSettings { PersistentPipelineCache = false });
			_square = Engine.CreateMesh<Vector2>([new(0, 0), new(1, 0), new(0, 1), new(1, 1)], Corner, [0, 1, 2, 2, 1, 3]);
			foreach (var shape in Enum.GetValues<TextureShape>())
			{
				var technique = new TechniqueDescriptor($"{shape.ToString().ToLowerInvariant()}_quads", Layout: Corner, Instance: Quad.Layout);
				Engine.DefineTechnique($"{shape}", technique);
				Engine.DefineTechnique($"{shape}, smooth", technique with { LinearFilter = true, Address = SamplerAddress.Repeat });
			}
			Engine.SetGraph(RenderGraph.Define(g =>
			{
				var screen = g.Backbuffer;
				g.Pass("quads").Writes(screen).Draw(this, static (ctx, scene) => scene.Record(ctx));
				g.Present(screen);
			}));
		}

		public void Clear() => _draws.Clear();

		public void Add(string technique, Texture texture, Quad[] quads) => Add(technique, Engine.CreateMaterial(technique, texture), quads);

		public void Add(string technique, Material material, Quad[] quads) => _draws.Add((technique, material, quads));

		public void Render(int frames)
		{
			var inputs = new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 };
			for (var frame = 0; frame < frames; frame++)
				Engine.Render(inputs);
		}

		public Frame Capture()
		{
			var path = Path.Combine(Path.GetTempPath(), $"kaldra-shaped-texture-{Guid.NewGuid():N}.png");
			try
			{
				Engine.RequestCapture(path);
				Render(frames: 3);
				return new Frame(PngReader.Read(path).Rgba);
			}
			finally
			{
				if (File.Exists(path))
					File.Delete(path);
			}
		}

		public void Dispose() => Engine.Dispose();

		private void Record(IRenderContext ctx)
		{
			foreach (var (technique, material, quads) in _draws)
				ctx.Draw(new DrawCall { Technique = technique, Mesh = _square, Material = material, Instances = DrawCall.From<Quad>(quads) });
		}
	}
}
