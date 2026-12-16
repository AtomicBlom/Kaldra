using System.Numerics;

namespace BinaryVibrance.Kaldra.Core.Graph;

/// <summary>
/// A resolution domain: everything declared in it renders at <see cref="Width"/>×<see cref="Height"/>.
/// This is the mechanism behind pixelation — render the whole world into a small
/// domain, then cross to the backbuffer with an explicit nearest-neighbour upscale.
/// <para>
/// A <c>Domain</c> is an immutable façade over the owning <see cref="GraphBuilder"/>: its
/// <see cref="Color(string,Format,Vector4?,bool)"/>/<see cref="Depth"/> verbs declare targets <em>into that builder</em>. Obtain one
/// from <see cref="Domain"/> or <see cref="GraphBuilder.Backbuffer"/>.
/// </para>
/// </summary>
public sealed class Domain
{
	private readonly GraphBuilder _graph;

	/// <summary>The domain's name (used in dumps and the graph hash).</summary>
	public string Name { get; }

	/// <summary>Width in pixels. For the backbuffer this is the native swapchain width at bake time.</summary>
	public int Width { get; }

	/// <summary>Height in pixels.</summary>
	public int Height { get; }

	/// <summary>True for the swapchain domain (native resolution, holds the present target).</summary>
	public bool IsBackbuffer { get; }

	/// <summary>
	/// For a <em>backbuffer-relative</em> domain (<see cref="GraphBuilder.Domain(string,float,int)"/>), the fraction
	/// of the native backbuffer this domain tracks — its pixel size is resolved against the swapchain at bake and
	/// re-resolved on every resize. 0 for a fixed-size domain (use <see cref="Width"/>/<see cref="Height"/>) or
	/// the native backbuffer domain (<see cref="IsBackbuffer"/>). A relative domain leaves Width/Height at 0; the
	/// backend computes its extent.
	/// </summary>
	public float RelativeScale { get; }

	/// <summary>
	/// MSAA sample count for targets in this domain (1 = no multisampling; otherwise a power of two). The
	/// backend creates this domain's colour/depth targets multisampled at this count. A multisampled target
	/// must be <em>resolved</em> to a single-sample target before it can be sampled or presented.
	/// </summary>
	public int Samples { get; }

	internal Domain(GraphBuilder graph, string name, int width, int height, bool isBackbuffer, float relativeScale = 0f, int samples = 1)
	{
		_graph = graph;
		Name = name;
		Width = width;
		Height = height;
		IsBackbuffer = isBackbuffer;
		RelativeScale = relativeScale;
		Samples = samples;
	}

	/// <summary>
	/// Declare a colour target in this domain. By default the engine clears it to <see cref="Vector4.Zero"/>
	/// (transparent black) on first write — the safe choice for g-buffer targets and UI textures. Pass
	/// <paramref name="clearValue"/> to use a specific colour instead. Set <paramref name="noClear"/> to skip
	/// the clear entirely (<c>LoadOp.DontCare</c>) — only correct when the first pass covers every pixel
	/// (fullscreen passes, bloom pyramid, SSAO output, etc.).
	/// </summary>
	public ColorHandle Color(string name, Format format, Vector4? clearValue = null, bool noClear = false) =>
		(ColorHandle)_graph.AddResource(name, format, ResourceKind.Color, this, scale: 1f, clearValue: clearValue, noClear: noClear);

	/// <summary>
	/// Declare a colour target at a fraction of the domain's resolution (used for mip chains —
	/// e.g. bloom's pyramid). <paramref name="scale"/> multiplies both width and height.
	/// </summary>
	public ColorHandle Color(string name, Format format, float scale, Vector4? clearValue = null, bool noClear = false) =>
		(ColorHandle)_graph.AddResource(name, format, ResourceKind.Color, this, scale, clearValue: clearValue, noClear: noClear);

	/// <summary>
	/// Declare a depth target in this domain. By default the engine clears it to 1 (the far plane) on first write.
	/// <para>
	/// Pass <paramref name="clearDepth"/> <c>0f</c> for <b>reversed-Z</b> — the far plane at 0 — which spends a float
	/// depth buffer's precision where a perspective divide needs it. It only works as a set: the projection must be
	/// reversed too (<c>Camera.Perspective(…, reversed: true)</c>) and every technique drawing into this target must
	/// test <see cref="DepthCompare.GreaterOrEqual"/>. Set <paramref name="noClear"/> to skip the clear entirely
	/// (<c>LoadOp.DontCare</c>), which is only correct when the first pass to write depth covers every pixel.
	/// </para>
	/// </summary>
	public DepthHandle Depth(string name, Format format, float clearDepth = 1f, bool noClear = false) =>
		(DepthHandle)_graph.AddResource(name, format, ResourceKind.Depth, this, scale: 1f, clearDepth: clearDepth, noClear: noClear);

	/// <summary>
	/// Declare a cube depth target in this domain: six square depth faces, each <see cref="Width"/> pixels a side, in one
	/// image — the omnidirectional shadow map a point light renders. Six passes each render one face
	/// (<c>.WritesDepth(cube.Face(CubeFace.PositiveX))</c> and so on, each through its own view-projection from
	/// <see cref="Geometry.CubeFaceProjection"/>), and a later pass samples the whole cube by direction
	/// (<c>.Samples(cube)</c>; a Slang <c>SamplerCube</c>, or <c>SamplerCubeShadow</c> for a comparison).
	/// <para>
	/// Each face is cleared to <paramref name="clearDepth"/> on its own first write — 1, or 0 for reversed-Z, which needs
	/// a reversed projection and a <see cref="DepthCompare.GreaterOrEqual"/> test as <see cref="Depth"/> describes.
	/// <paramref name="noClear"/> skips those clears, which is only correct when each face's first pass covers all of it.
	/// </para>
	/// </summary>
	/// <exception cref="NotSupportedException">The domain follows the swapchain (a cube's faces must be a fixed size), is
	/// not square, or is multisampled (a sampled depth target has no resolve).</exception>
	/// <exception cref="ArgumentException"><paramref name="format"/> is not a depth format.</exception>
	public DepthCubeHandle DepthCube(string name, Format format, float clearDepth = 1f, bool noClear = false)
	{
		if (IsBackbuffer || RelativeScale > 0f)
			throw new NotSupportedException($"Cube target '{name}' is declared on domain '{Name}', which follows the swapchain. A cube's faces are a fixed size: declare it on a fixed-size square domain, g.Domain(name, size, size).");
		if (Width != Height)
			throw new NotSupportedException($"Cube target '{name}' is declared on domain '{Name}' ({Width}x{Height}). A cube's faces are square: declare it on a domain whose width and height are equal.");
		if (Samples > 1)
			throw new NotSupportedException($"Cube target '{name}' is declared on multisampled domain '{Name}' ({Samples}x). A cube is sampled, and a multisampled depth target has no resolve: declare it on a single-sample domain.");
		if (format != Format.Depth32F)
			throw new ArgumentException($"Cube target '{name}' is declared as {format}; a cube depth target needs a depth format ({Format.Depth32F}).", nameof(format));
		return (DepthCubeHandle)_graph.AddResource(name, format, ResourceKind.Depth, this, scale: 1f, clearDepth: clearDepth, noClear: noClear, cube: true);
	}

	/// <summary>
	/// Declare a <see cref="ResourceKind.Persistent"/> target sized to this domain — contents survive across
	/// frames and its memory is never aliased. Use a tiny domain (e.g. 1×1) for a scalar
	/// history like the auto-exposure value. (<see cref="GraphBuilder.Persistent"/> is the screen-sized
	/// form anchored to the backbuffer domain.)
	/// <para>
	/// On a <b>fixed-size</b> domain the contents also survive a window resize, since nothing about the image needs to
	/// change. A domain that follows the swapchain (the backbuffer domain, or one declared with a relative scale) makes
	/// this a screen-sized target instead, which a resize reallocates at the new extent — see
	/// <see cref="GraphBuilder.Persistent"/> for what that costs.
	/// </para>
	/// <para>
	/// A pass that <c>.Writes</c> it draws it afresh: the image is cleared as any colour target is, even in a frame where
	/// the pass draws nothing. One that draws into it only in some frames, or over what is there, <c>.Blends</c> it.
	/// </para>
	/// </summary>
	public ColorHandle Persistent(string name, Format format) =>
		(ColorHandle)_graph.AddResource(name, format, ResourceKind.Persistent, this, scale: 1f);

	/// <summary>
	/// Declare an image with a memory of one frame sized to this domain: passes write <see cref="HistoryPair.Current"/> and
	/// sample <see cref="HistoryPair.Previous"/>, which is what they wrote last frame. See <see cref="HistoryPair"/> for the
	/// rules. (<see cref="GraphBuilder.History"/> is the screen-sized form.)
	/// <para>
	/// On a <b>fixed-size</b> domain last frame's contents survive a window resize; on one that follows the swapchain both
	/// images are reallocated at the new extent and last frame's is undefined, as on the graph's first frame.
	/// </para>
	/// </summary>
	/// <param name="name">The name of <see cref="HistoryPair.Current"/>; <see cref="HistoryPair.Previous"/> is <c>name.previous</c>.</param>
	/// <param name="format">The format of both images.</param>
	/// <param name="noClear">Skip the clear before the frame's first raster write, as <see cref="ColorHandle.NoClear"/>
	/// does: only correct when that pass covers every pixel.</param>
	public HistoryPair History(string name, Format format, bool noClear = false) =>
		_graph.AddHistory(name, format, this, noClear);

	/// <summary>The pixel dimensions of a target at the given scale within this domain.</summary>
	public (int Width, int Height) Resolve(float scale) =>
		((int)MathF.Round(Width * scale), (int)MathF.Round(Height * scale));
}
