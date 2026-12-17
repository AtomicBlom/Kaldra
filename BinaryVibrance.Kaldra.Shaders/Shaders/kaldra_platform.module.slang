// Per-target macros, and the clip-space helpers every target shares. The same Slang source compiles to SPIR-V, DXIL,
// and WGSL.
//
// Macros only. A shader #includes this file, so anything else declared here would be compiled inside that shader, where
// the shader's own names hide the built-ins a function body calls (a ConstantBuffer named `mul` turns every mul() into a
// call on that buffer). A function goes in a module of its own that shaders import, as kaldraWorldFromDepth does in
// kaldra_depth.module.slang: a module resolves its names in its own scope.
//
// Resources name no binding, slot or register. Slang gives each target its own numbers in declaration order, written to
// a reflection sidecar per target (<name>.json, .dxil.json, .wgsl.json), and every backend binds by what that sidecar
// says: Vulkan by SPIR-V binding, DirectX 12 by register (its root signature built at them), WebGPU by WGSL binding.
// What a pass supplies fills a shader's slots in declaration order, kind by kind (sampled textures, storage buffers,
// uniform buffers), so declaration order is the one thing a shader states.
//
// The push-constant block is the exception: WGSL has none, so KALDRA_WGSL lowers it to an ordinary uniform parameter.
// Metal has none either: KALDRA_METAL makes it a uniform too, which Slang gathers into a GlobalParams buffer, and marks it
// with an attribute the sidecar carries (userAttribs), which is how the Metal backend tells it from any other uniform.
// The attribute's declaration is the one thing here that is not a macro; its name is one no shader will use.
#ifdef KALDRA_WGSL
#define KALDRA_PUSH_CONSTANT uniform
#elif defined(KALDRA_METAL)
[__AttributeUsage(_AttributeTargets.Var)]
struct KaldraPushConstantAttribute {};
#define KALDRA_PUSH_CONSTANT [KaldraPushConstant] uniform
#else
#define KALDRA_PUSH_CONSTANT [[vk::push_constant]]
#endif

// The semantic of a vertex shader's vertex index, for a shader that makes its own geometry from it in a draw that starts
// at vertex 0, where every target counts from 0. SV_VertexID in SPIR-V subtracts the draw's base vertex, which needs
// the DrawParameters capability; MoltenVK can't translate that for some Apple GPUs, the iOS simulator's among them.
// SPIR-V (KALDRA_SPIRV) takes gl_VertexIndex as it is instead. DXIL and WGSL keep SV_VertexID, which they read directly.
#ifdef KALDRA_SPIRV
#define KALDRA_VERTEX_ID SV_VulkanVertexID
#else
#define KALDRA_VERTEX_ID SV_VertexID
#endif

// Clip space is Y-up on every backend: NDC y = +1 is the top row of the target and -1 the bottom (DirectX 12 and WebGPU
// natively, Vulkan through a negative-height viewport). Texels, pixels and uvs run the other way, row 0 at the top, so
// a shader that builds a clip position from one of them, or a uv from a clip position, negates Y. A camera's
// view-projection needs none of this: it maps a right-handed, +Y-up view straight into that clip space. The macros
// below are the one place the flip is written.

// Clip-space position for a fullscreen-triangle pass, from its 0..2 uv. uv row 0 goes to NDC y = +1, the top of the
// target, so the uv the triangle interpolates samples a texture the right way up.
#define KALDRA_FULLSCREEN_POS(uv) float4((uv).x * 2.0 - 1.0, 1.0 - (uv).y * 2.0, 0.0, 1.0)

// Clip-space position for a vertex authored in -1..1 with y running down the target, the way a uv does (-1 the top
// row): a shader that fabricates its geometry from SV_VertexID with no camera. The same flip as KALDRA_FULLSCREEN_POS,
// taking -1..1 rather than a 0..1 uv.
#define KALDRA_CLIP_POS(xy) float4((xy).x, -(xy).y, 0.0, 1.0)

// Screen uv (0..1, top-left origin) of a clip-space position, for a shader that reprojects a world point back to
// screen to sample a G-buffer there (SSAO, screen-space reflections, …). NDC y = +1 is uv row 0, so uv.y runs against
// ndc.y; uv.x runs with ndc.x. Takes the raw clip vector (before the perspective divide) and divides internally.
#define KALDRA_CLIP_TO_UV(clip) float2((clip).x / (clip).w * 0.5 + 0.5, 0.5 - (clip).y / (clip).w * 0.5)

// Clip-space position of a screen uv (0..1, top-left origin) at a depth read from a depth target: the inverse of
// KALDRA_CLIP_TO_UV, for a shader that rebuilds a pixel's position from depth (deferred lighting, fog, decals). Multiply
// it by the inverse of the view-projection the depth was rendered through (Camera.InverseViewProjection) and divide by
// w; kaldraWorldFromDepth (kaldra_depth.module.slang) does both. Depth passes through: it runs 0..1 on every backend.
// The uv is the pixel's centre — what a fullscreen pass interpolates from KALDRA_FULLSCREEN_POS, or (pixel + 0.5) / size
// in compute.
#define KALDRA_UV_TO_CLIP(uv, depth) float4((uv).x * 2.0 - 1.0, 1.0 - (uv).y * 2.0, (depth), 1.0)

// Clip-space position for a 2D overlay/UI vertex, from its surface-pixel position (top-left origin) and the
// pixel -> -1..1 scale + translate push (2/w, 2/h, -1, -1). The push maps pixel row 0 to -1; negating the result puts
// it at NDC y = +1, the top of the target.
#define KALDRA_OVERLAY_POS(px, scale, translate) float4((px).x * (scale).x + (translate).x, -((px).y * (scale).y + (translate).y), 0.0, 1.0)
