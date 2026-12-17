using System.Numerics;
using BinaryVibrance.Kaldra.Core.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>The immutable graph: hashing, dump, present, and the reference frame composing end to end.</summary>
public class RenderGraphTests
{
	// A small but representative graph used as the baseline for hash sensitivity tests.
	private static RenderGraph Baseline() => RenderGraph.Define(g =>
	{
		var world = g.Domain("world", 320, 180);
		var albedo = world.Color("albedo", Format.Rgba8Srgb);
		var lit = world.Color("lit", Format.Rgba16F);
		g.Pass("gbuffer").Writes(albedo);
		g.Pass("lighting").Samples(albedo).Writes(lit);
		g.Present(g.Backbuffer);
	});

	[Test]
	public void Hash_is_deterministic_across_identical_builds() =>
		Baseline().Hash().ShouldBe(Baseline().Hash());

	[Test]
	public void Hash_ignores_record_callbacks()
	{
		var withEmpty = RenderGraph.Define(g => g.Domain("world", 320, 180).Color("a", Format.Rgba8Srgb));
		var a = RenderGraph.Define(g =>
		{
			var c = g.Domain("world", 320, 180).Color("a", Format.Rgba8Srgb);
			g.Pass("p").Writes(c).Draw(_ => { });
		});
		var b = RenderGraph.Define(g =>
		{
			var c = g.Domain("world", 320, 180).Color("a", Format.Rgba8Srgb);
			g.Pass("p").Writes(c).Draw(ctx => { _ = ctx.DeltaTime; });
		});

		// Different delegate bodies, identical structure -> identical hash. (withEmpty differs: no pass.)
		b.Hash().ShouldBe(a.Hash());
		a.Hash().ShouldNotBe(withEmpty.Hash());
	}

	[Test]
	public void Hash_is_insensitive_to_the_order_a_pass_names_its_inputs_in()
	{
		static RenderGraph Graph(bool swapped) => RenderGraph.Define(g =>
		{
			var world = g.Domain("world", 320, 180);
			var a = world.Color("a", Format.Rgba8Srgb);
			var b = world.Color("b", Format.Rgba8Srgb);
			var lit = world.Color("lit", Format.Rgba16F);
			g.Pass("seed").Writes(a, b);
			// Which comes first of an input and an output says nothing either: only outputs are numbered.
			_ = swapped ? g.Pass("p").Writes(lit).Samples(b, a) : g.Pass("p").Samples(a, b).Writes(lit);
		});

		Graph(swapped: true).Hash().ShouldBe(Graph(swapped: false).Hash());
	}

	[Test]
	public void Hash_is_sensitive_to_the_order_a_pass_names_its_colour_outputs_in()
	{
		// The order is which image each of the shader's outputs reaches, across .Writes and .Blends alike.
		static string Hash(Func<PassBuilder, ColorHandle, ColorHandle, PassBuilder> outputs) => RenderGraph.Define(g =>
		{
			var world = g.Domain("world", 320, 180);
			var a = world.Color("a", Format.Rgba8Srgb);
			var b = world.Color("b", Format.Rgba8Srgb);
			g.Pass("seed").Writes(a, b);
			outputs(g.Pass("p"), a, b);
		}).Hash();

		Hash((p, a, b) => p.Writes(b, a)).ShouldNotBe(Hash((p, a, b) => p.Writes(a, b)));
		Hash((p, a, b) => p.Blends(b).Blends(a)).ShouldNotBe(Hash((p, a, b) => p.Blends(a).Blends(b)));
		Hash((p, a, b) => p.Blends(b).Writes(a)).ShouldNotBe(Hash((p, a, b) => p.Writes(a).Blends(b)));
		// Named in one .Writes or in two, the order is the same.
		Hash((p, a, b) => p.Writes(b).Writes(a)).ShouldBe(Hash((p, a, b) => p.Writes(b, a)));
	}

	[Test]
	public void Hash_is_sensitive_to_pass_order()
	{
		// Program order is a real derivation input, so swapping passes must change the hash.
		var xy = RenderGraph.Define(g =>
		{
			var world = g.Domain("world", 320, 180);
			var x = world.Color("x", Format.Rgba8Srgb);
			var y = world.Color("y", Format.Rgba8Srgb);
			g.Pass("px").Writes(x);
			g.Pass("py").Writes(y);
		});
		var yx = RenderGraph.Define(g =>
		{
			var world = g.Domain("world", 320, 180);
			var x = world.Color("x", Format.Rgba8Srgb);
			var y = world.Color("y", Format.Rgba8Srgb);
			g.Pass("py").Writes(y);
			g.Pass("px").Writes(x);
		});

		yx.Hash().ShouldNotBe(xy.Hash());
	}

	[Test]
	public void Hash_is_sensitive_to_format()
	{
		var srgb = RenderGraph.Define(g => g.Domain("world", 320, 180).Color("a", Format.Rgba8Srgb));
		var hdr = RenderGraph.Define(g => g.Domain("world", 320, 180).Color("a", Format.Rgba16F));
		hdr.Hash().ShouldNotBe(srgb.Hash());
	}

	[Test]
	public void Hash_is_sensitive_to_write_vs_blend()
	{
		var writes = RenderGraph.Define(g =>
		{
			var lit = g.Domain("world", 320, 180).Color("lit", Format.Rgba16F);
			g.Pass("p").Writes(lit);
		});
		var blends = RenderGraph.Define(g =>
		{
			var lit = g.Domain("world", 320, 180).Color("lit", Format.Rgba16F);
			g.Pass("p").Blends(lit);
		});
		blends.Hash().ShouldNotBe(writes.Hash());
	}

	// The hash is the bake key: SetGraph skips the GPU rebuild when it matches. So every declaration the Execute layer
	// or a backend *derives* from has to be in it — anything left out means two graphs that need different GPU work
	// hash equal, and the second one silently keeps the first one's.
	[Test]
	public void Hash_is_sensitive_to_clear_colour()
	{
		var black = RenderGraph.Define(g => g.Domain("world", 320, 180).Color("a", Format.Rgba8Srgb, clearValue: Vector4.Zero));
		var white = RenderGraph.Define(g => g.Domain("world", 320, 180).Color("a", Format.Rgba8Srgb, clearValue: Vector4.One));
		white.Hash().ShouldNotBe(black.Hash());
	}

	[Test]
	public void Hash_is_sensitive_to_noclear()
	{
		var cleared = RenderGraph.Define(g => g.Domain("world", 320, 180).Color("a", Format.Rgba8Srgb));
		var dontCare = RenderGraph.Define(g => g.Domain("world", 320, 180).Color("a", Format.Rgba8Srgb, noClear: true));
		dontCare.Hash().ShouldNotBe(cleared.Hash());
	}

	[Test]
	public void Hash_is_sensitive_to_the_depth_clear_value()
	{
		var conventional = RenderGraph.Define(g => g.Domain("world", 320, 180).Depth("d", Format.Depth32F));
		var reversedZ = RenderGraph.Define(g => g.Domain("world", 320, 180).Depth("d", Format.Depth32F, clearDepth: 0f));
		reversedZ.Hash().ShouldNotBe(conventional.Hash());
	}

	[Test]
	public void Hash_is_sensitive_to_a_readback_edge()
	{
		var plain = RenderGraph.Define(g =>
		{
			var ids = g.Domain("world", 320, 180).Color("ids", Format.R16F);
			g.Pass("p").Writes(ids);
		});
		var readBack = RenderGraph.Define(g =>
		{
			var ids = g.Domain("world", 320, 180).Color("ids", Format.R16F);
			g.Pass("p").Writes(ids);
			g.Readback(ids);
		});
		readBack.Hash().ShouldNotBe(plain.Hash());
	}

	[Test]
	public void Hash_is_sensitive_to_growable_storage()
	{
		var fixedSize = RenderGraph.Define(g => g.Storage<Vector4>("lights", 16));
		var growable = RenderGraph.Define(g => g.Storage<Vector4>("lights", 16, growable: true));
		growable.Hash().ShouldNotBe(fixedSize.Hash());
	}

	[Test]
	public void Present_target_is_recorded()
	{
		var graph = Baseline();
		graph.PresentTarget.ShouldNotBeNull();
		graph.PresentTarget!.IsBackbuffer.ShouldBeTrue();
	}

	[Test]
	public void Graph_without_present_has_null_target()
	{
		var graph = RenderGraph.Define(g => g.Domain("world", 320, 180).Color("a", Format.Rgba8Srgb));
		graph.PresentTarget.ShouldBeNull();
	}

	[Test]
	public void Dump_mentions_domains_resources_passes_and_present()
	{
		var dump = Baseline().Dump();
		dump.ShouldContain("world");
		dump.ShouldContain("albedo");
		dump.ShouldContain("lighting");
		dump.ShouldContain("Present: <backbuffer>");
	}

	/// <summary>
	/// Reference-frame shape: deferred geometry
	/// → lighting → forward transparency → nearest upscale → HUD → present. Proves the vocabulary composes.
	/// </summary>
	[Test]
	public void Reference_frame_shape_composes()
	{
		ColorHandle? lit = null;
		DepthHandle? depth = null;
		var graph = RenderGraph.Define(g =>
		{
			var world = g.Domain("world", 320, 180);
			var screen = g.Backbuffer;

			var albedo = world.Color("albedo", Format.Rgba8Srgb);
			var normal = world.Color("normal", Format.Rgb10A2);
			var material = world.Color("material", Format.Rgba8Unorm);
			var d = world.Depth("depth", Format.Depth32F);
			var l = world.Color("lit", Format.Rgba16F);
			depth = d;
			lit = l;

			g.Pass("gbuffer").Writes(albedo, normal, material).WritesDepth(d);
			g.Pass("lighting").Samples(albedo, normal, material, d).Writes(l);
			g.Pass("transparent").Blends(l).ReadsDepth(d);
			g.Pass("upscale").Samples(l).Writes(screen);
			g.Pass("hud").Writes(screen);
			g.Present(screen);
		});

		graph.Passes.Select(p => p.Name).ShouldBe(new[] { "gbuffer", "lighting", "transparent", "upscale", "hud" });

		// Two domains: the low-res world plus the native backbuffer.
		graph.Domains.Length.ShouldBe(2);

		// lit is produced by lighting and accumulated onto by transparent.
		graph.Passes.Single(p => p.Name == "lighting").ResourcesWith(AccessKind.Write).ShouldContain(r => r == lit);
		graph.Passes.Single(p => p.Name == "transparent").ResourcesWith(AccessKind.Blend).ShouldContain(r => r == lit);

		// depth is written once and only read by the transparent pass.
		graph.Passes.Single(p => p.Name == "gbuffer").ResourcesWith(AccessKind.WriteDepth).ShouldContain(r => r == depth);
		graph.Passes.Single(p => p.Name == "transparent").ResourcesWith(AccessKind.ReadDepth).ShouldContain(r => r == depth);

		// Both backbuffer writers target the one swapchain resource; present points at it.
		graph.PresentTarget!.IsBackbuffer.ShouldBeTrue();
	}
}
