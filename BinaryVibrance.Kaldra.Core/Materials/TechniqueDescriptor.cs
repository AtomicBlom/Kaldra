using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;

namespace BinaryVibrance.Kaldra.Core.Materials;

/// <summary>
/// A backend-neutral description of a drawing/dispatch technique, registered with the engine under a logical
/// name via <see cref="IEngine.DefineTechnique"/> and referenced from a pass closure by that name
/// (<c>ctx.FullScreen("lighting", …)</c>). This is the describe-layer technique vocabulary:
/// it names the <em>shader logically</em> — not by a backend artifact path — and states the technique's
/// <em>shape</em> (how many inputs it samples, whether it reads geometry, its blend equation). The backend
/// resolves <see cref="Shader"/> to its own bytecode (SPIR-V for Vulkan, DXIL for DX12) and
/// bakes the pipeline, so no graphics-API artifact name ever appears in app code.
/// <para>
/// The <em>descriptor-binding counts</em> (how many sampled inputs, storage images, and storage buffers the
/// shader binds) are <b>not stated here</b> — the backend derives them from the shader's reflection metadata,
/// so the app does not hand-count them. What remains are the
/// pieces reflection can't infer: the logical shader/entry names and the fixed-function pipeline <em>intent</em>
/// (does it read geometry, how does it blend, which sampler filter).
/// </para>
/// </summary>
/// <param name="Shader">Logical shader name (e.g. <c>"fullscreen"</c>); the backend resolves it to bytecode + reflection.</param>
/// <param name="VertexEntry">Vertex (or, for a graphics technique, vertex-stage) entry-point name.</param>
/// <param name="FragmentEntry">Fragment entry-point name — or, for a compute technique, the single compute entry point.</param>
/// <param name="HasVertexInput">True if the technique reads a <see cref="Vertex"/> stream (a mesh technique) rather than fabricating a fullscreen triangle.</param>
/// <param name="Blend">The blend equation — pairs with a pass that <c>.Blends</c> its target (alpha-over for transparency, additive for bloom).</param>
/// <param name="LinearFilter">Sample inputs with a linear (rather than nearest) filter — smooth filtering for bloom's down/upsample; nearest elsewhere keeps the pixel grid crisp. A linear technique can't sample a 32-bit float target (<see cref="Format.R32F"/>, <see cref="Format.Rg32F"/>, <see cref="Format.Rgba32F"/>) on a device without <see cref="EngineCapabilities.Float32Filterable"/>: the draw throws, so a technique that reads one is nearest.</param>
/// <param name="HasFragmentPush">True if the shader's fragment (or compute) stage reads a small inline scalar block (up to sixteen floats) — the per-pass scalar channel (JFA step, hovered id, exposure rate, a light-space matrix).</param>
/// <param name="IsCompute">True for a compute technique: one compute entry point (in <see cref="FragmentEntry"/>, the slot it rides — <see cref="Compute"/> is the way to build one), dispatched rather than drawn.</param>
/// <param name="Address">How the technique's sampler treats out-of-range texture coordinates — <see cref="SamplerAddress.Clamp"/> (the default, which suits a fullscreen/post pass) or <see cref="SamplerAddress.Repeat"/> for a technique that tiles a texture across geometry or over a frame. It goes for every texture the technique samples.</param>
/// <param name="Layout">The per-vertex layout the technique consumes. Defaults to <see cref="VertexLayout.MeshStandard"/> when <paramref name="HasVertexInput"/> is set and this is null, so existing pos/normal/uv techniques need no change. What a draw reads its vertices from must share the layout: the mesh, or the buffer in <see cref="DrawCall.SkinnedVertices"/>.</param>
/// <param name="Instance">The per-instance vertex stream a technique consumes, or null for a non-instanced technique. The backend places it at the layout's own <see cref="VertexLayout.Binding"/> — binding 1 alongside a per-vertex mesh (e.g. <see cref="VertexLayout.Transform"/>, the usual instanced draw), or binding 0 outright when there is no per-vertex mesh (a GPU-particle stream the compute fills). The instance data's stride must match its <see cref="VertexLayout.Stride"/>.</param>
/// <param name="HasListPush">True for a draw-list technique (<c>ctx.DrawList</c>): a small all-stage push block (vertex + fragment) whose final slot the backend rewrites with each command's <c>Tag</c>. Distinct from <paramref name="HasFragmentPush"/> (fragment-only scalar block) and the vertex-only MVP push.</param>
/// <param name="Cull">Which triangle faces the rasterizer discards — <see cref="CullMode.None"/> (the default, draw both faces), <see cref="CullMode.Back"/> for solid closed geometry, or <see cref="CullMode.Front"/>. Front faces are counter-clockwise; register a separate technique for a shader you want drawn both single- and double-sided.</param>
/// <param name="DepthTest">The depth comparison a fragment must pass to survive, when the pass has a depth target. <see cref="DepthCompare.LessOrEqual"/> (the default) is the conventional near-is-0 buffer; <see cref="DepthCompare.GreaterOrEqual"/> is its reversed-Z counterpart and must be paired with a depth target cleared to 0 and a reversed projection.</param>
/// <param name="Bias">A constant + slope-scaled depth offset for this technique, or null (the default) for none. The shadow-acne knob; see <see cref="DepthBias"/> for why the constant term is not portable between backends but the slope-scaled term is.</param>
/// <param name="SampleCompare">The function a texture the shader reads by comparison (a <c>Sampler2DShadow</c> read with <c>SampleCmp</c>) compares its reference with the stored depth by: the reference passes when <c>reference [compare] stored</c>, so a reversed-depth shadow map takes <see cref="DepthCompare.GreaterOrEqual"/>. Which inputs compare is found in the shader; a technique whose shader compares must name this, and one whose shader doesn't must not. Comparison samplers filter (2×2 PCF in hardware) and clamp to the edge.</param>
/// <param name="AlphaToCoverage">In a multisampled pass, whether the fragment's alpha decides how many of its samples it covers, so a cut-out (a leaf, a fence's wire) is edged as smoothly as geometry rather than stepped by a discard. No effect in a pass of one sample.</param>
public readonly record struct TechniqueDescriptor(
	string Shader,
	string VertexEntry = "vertexMain",
	string FragmentEntry = "fragmentMain",
	bool HasVertexInput = false,
	BlendMode Blend = BlendMode.None,
	bool LinearFilter = false,
	bool HasFragmentPush = false,
	bool IsCompute = false,
	SamplerAddress Address = SamplerAddress.Clamp,
	VertexLayout? Layout = null,
	VertexLayout? Instance = null,
	bool HasListPush = false,
	CullMode Cull = CullMode.None,
	DepthCompare DepthTest = DepthCompare.LessOrEqual,
	DepthBias? Bias = null,
	DepthCompare? SampleCompare = null,
	bool AlphaToCoverage = false)
{
	/// <summary>The conventional compute entry-point name, and the one the shader build compiles by.</summary>
	public const string DefaultComputeEntry = "computeMain";

	/// <summary>
	/// A compute technique: one entry point, dispatched via <c>ctx.Dispatch</c> rather than drawn. Name the entry as
	/// it appears in the shader source — the default matches the conventional <c>computeMain</c> the shader build
	/// compiles by. What a given target's bytecode ends up calling that entry internally is the backend's problem to
	/// resolve, not the author's.
	/// </summary>
	/// <param name="shader">Logical shader name; the backend resolves it to bytecode + reflection.</param>
	/// <param name="entry">The compute entry-point name as declared in the shader source.</param>
	/// <param name="hasFragmentPush">True if the compute stage reads the inline scalar block (up to sixteen floats).</param>
	/// <param name="sampleCompare">
	/// The function a texture the shader reads by comparison compares by, as <see cref="SampleCompare"/> for a draw: a
	/// <c>Sampler2DShadow</c> or <c>SamplerCubeShadow</c> read with <c>SampleCmpLevelZero</c> (compute has no derivatives,
	/// so not <c>SampleCmp</c>) — a shadow map or a cube depth target tested from compute. Name it exactly when the shader
	/// compares.
	/// </param>
	public static TechniqueDescriptor Compute(string shader, string entry = DefaultComputeEntry, bool hasFragmentPush = false, DepthCompare? sampleCompare = null) =>
		new(shader, VertexEntry: entry, FragmentEntry: entry, IsCompute: true, HasFragmentPush: hasFragmentPush, SampleCompare: sampleCompare);

	/// <summary>
	/// The compute entry-point name for a technique built by <see cref="Compute"/> — an alias for
	/// <see cref="FragmentEntry"/>, the slot a compute entry rides, so backend code can read the intent rather than
	/// the storage.
	/// </summary>
	public string ComputeEntry => FragmentEntry;
}
