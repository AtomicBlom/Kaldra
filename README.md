# Kaldra

A declarative, render-graph-driven rendering engine for .NET 11, running on **Vulkan and DirectX 12 at pixel parity**.

You declare *what* each render pass reads and writes; Kaldra derives ordering, barriers, image-layout transitions, transient memory aliasing, and CPU↔GPU synchronisation. The procedural, struct-heavy graphics-API code is quarantined in a backend layer and never leaks into the authoring API.

> **Docs map.** This README is *what Kaldra does and how to use it.* [`Planning.md`](Planning.md) is the design bible and forward roadmap. `CLAUDE.md` is the operational guide. The UI track has its own bible at [Vysara's `Planning.md`](https://github.com/AtomicBlom/Vysara/blob/main/Planning.md).

## Implemented features

**Core render graph**
- Declare reads/writes per pass; the engine derives pass ordering, every barrier and image-layout transition, transient-memory aliasing (non-overlapping lifetimes share memory), and frame pacing.
- Immutable, hashable graph + technique descriptions, baked and cached by hash.
- Reusable sub-graphs compose as plain extension methods, and `using (g.Scope("left"))` instantiates one twice in a graph without the fragment taking a prefix parameter; ping-pong is two handles swapped in a normal loop.
- GPU→CPU readback as a first-class edge (`g.Readback`), resolving 1–2 frames later.

**Two backends at pixel parity, and two more**
- **Vulkan 1.3** — dynamic rendering (no renderpass/framebuffer objects), synchronization2, timeline semaphores.
- **DirectX 12** — PSOs, fences, placed-resource aliasing, signed offline DXIL.
- An automated parity test plus golden-image regression keep the two backends pixel-identical.
- **WebGPU** — in the browser under .NET WebAssembly, a frame's GPU work crossing to JavaScript once.
- **Metal** — on iPhone and iPad, through the Objective-C runtime with no per-frame allocation, Metal Shading Language compiled from the same Slang.

**Lighting & shadows** — deferred G-buffer + multi-light lighting; forward alpha-blend transparency; single shadow map **and** cascaded shadow maps (per-pixel cascade selection); omnidirectional (point-light) shadows through cube depth targets — `Domain.DepthCube`, rendered a face per pass and sampled whole by direction (`SamplerCube` or `SamplerCubeShadow`), with `CubeFaceProjection` building the six face matrices and the depth a shader compares against; SSAO + blur; tangent-space normal mapping.

**Post & HDR** — bloom pyramid (Karis-averaged downsample, tent upsample); auto-exposure (cross-frame `Persistent` + compute) + tonemap; HDR (scRGB) display output, captured with `IEngine.RequestCapture("frame.exr")` to a half-float OpenEXR file that keeps its highlights (a `.png` path writes 8-bit SDR); a callback in place of the path hands the app the frame's pixels, to show or draw on, and `CaptureWriter.Write` writes them to either kind of file with text kept beside them; JFA world-space outlines + GPU→CPU cursor picking.

**Temporal** — `g.History` gives a pass last frame's image to sample while it writes this frame's, from raster or compute, with nothing copied: what temporal accumulation and temporal antialiasing build on.

**Compute & precision helpers** — persistent GPU buffers that compute passes update with atomics across frames and later passes read (`g.PersistentBuffer`, `.Reads(buffer)`); depth comparison in compute, 2D and cube (`TechniqueDescriptor.Compute(…, sampleCompare:)`); dispatching over a target's live size (`ctx.Dispatch(technique, over, groupSize, …)`); world positions rebuilt from depth the same way on every backend (`kaldraWorldFromDepth`, `Camera.InverseViewProjection`); full-precision `Rg32F`/`Rgba32F` targets.

**Assets & materials** — image decode (StbImageSharp) with gamma-correct CPU-generated mips, including cube and `Rgba16F` HDR sources; glTF loading (SharpGLTF) that walks the node graph, bakes world transforms, keeps the places empty nodes name, and imports skins + animation clips; a `Material` multi-texture binding abstraction that fills a technique's reflected sampler slots. Meshes and textures can be released when the app is done with them: the handle dies at once and the GPU memory is freed once no frame in flight can read it.

**Geometry & instancing** — explicit packed vertex layouts (`MeshStandard`/`MeshSkinned`/`Overlay`/`Transform`); CPU-uploaded **and** GPU-compute-filled instancing; an optional `Scene` draw-list with CPU frustum culling.

**Skeletal animation** — GPU compute pre-skin (`ctx.DispatchSkin`): sample a clip into a bone palette, skin the bind pose once into a transient buffer, draw it with the ordinary forward technique.

**GPU particles** — a compute pass writes a storage buffer; a draw consumes it as an instance stream (the engine derives the compute→vertex barrier). Foliage instancing + wind rides the same path.

**Textures of every shape** — flat images, cubes, **arrays** (many images of one size, picked by number: sprites and tiles that never bleed into each other) and **volumes** (noise, fog, tables of colours), on every backend; made whole, or blank and filled a layer at a time, with their mips kept up to date by the engine; an array cut from a tile sheet or loaded from files; and a texture that isn't the shape its shader samples refused by name.

**2D / pixel-art** — sprite & tilemap batching, 2D deferred normal-mapped lighting, parallax layers, sprite-sheet animation, and a low-res world domain + nearest upscale (the upscale *is* the pixelation). Stylized toon/ramp lighting and a sky + day/night cycle.

**Debug & profiling spine** — per-pass GPU timing HUD (Vulkan, DirectX 12, and Metal on Apple GPUs), a resource / G-buffer channel viewer, shader/asset hot-reload, render-graph export (`Dump`/DOT/JSON), a detached debug camera + frustum freeze, and a Dear ImGui debug HUD.

**Draw throughput** — 10,000 *discrete* draws (own model matrix, own material — not one instanced call) render on both backends with **zero managed allocations per frame**. Materials keep their descriptor tables rather than rewriting them per draw, redundant pipeline/geometry re-binds are elided, each pass's barriers go in one submission, resource uploads batch into the frame instead of draining the GPU per resource, and compiled pipelines persist between runs. The `Draw Scale` demo is the workload; `DrawScaleTests` is the headless gate and prints µs/draw — reported, never asserted, since it moves with machine and driver.

**Game UI** — [`BinaryVibrance.Vysara`](https://github.com/AtomicBlom/Vysara), a standalone WinUI-3-compatible, NativeAOT-clean XAML UI runtime, rendered through Kaldra's neutral draw-list path (the same one ImGui uses). Beyond controls and text it draws WinUI's shapes (`Rectangle`, `Ellipse`, `Line`, `Polyline`, `Polygon`, `Path` with path markup) with every stroke join, cap and dash, linear gradients on fills and strokes, `UIElement.Clip` and image brushes, as tessellated vector triangles antialiased over one pixel at any angle; a translucent stroke stays one colour where it crosses itself, and Vysara's `vysara:StrokeTrim` and along-length stroke gradients animate draw-on reveals. Text is MTSDF glyphs, sharp at any scale, with `vysara:TextEffects` outlines and soft or hard shadows drawn from the same atlas in the same draw, and tabular figures through `Typography.NumeralAlignment`. The `Vector UI` demo shows them all from one XAML page, and the GPU is held to Vysara's CPU rasterizer on that page and on text with every effect. The UI demos are held to the same golden-image and cross-backend parity tests as the rest of the gallery, with a check that their UI actually reaches the frame, and the vertex and command structs Vysara hands Kaldra without a copy are guarded field by field.

## How to use it

### Author a render graph

A graph is built once with `RenderGraph.Define` (it's immutable and cached); you set it on the engine with `engine.SetGraph`, then call `engine.Render(frameInputs)` each frame. You declare each pass's resources and read/write intent — never the order or the barriers. **Kaldra owns no scene**; you submit your own draw list:

```csharp
var graph = RenderGraph.Define(g =>
{
    var screen   = g.Backbuffer;                              // the swapchain target
    var depth    = g.Screen.Depth("depth", Format.Depth32F);
    var viewProj = g.Constants<Matrix4x4>("camera.viewproj"); // a per-frame uniform channel

    g.Pass("opaque")
        .Reads(viewProj)             // declared inputs/outputs — ordering & barriers are derived
        .Writes(screen)
        .WritesDepth(depth)
        .Draw(ctx =>
        {
            foreach (var obj in visibleObjects)        // your own culled draw list, however you build it
            {
                var call = DrawCall.Create(obj.Mesh, "lit");
                call.Material = obj.Material;
                var model = obj.ModelMatrix;
                call.SetUniforms(ref model);           // a per-draw block, matching the shader's cbuffer
                ctx.Draw(call);
            }
        });

    g.Present(screen);
});
engine.SetGraph(graph);
```

### The pass-builder verbs

These are the whole scheduling vocabulary — you declare intent and the engine derives ordering, barriers, and layout transitions:

| Verb | Meaning |
|---|---|
| `.Writes(r)` | produce a colour target (the engine may clear it) |
| `.Blends(r)` | read-modify-write: load the existing contents + blend (accumulate) |
| `.Samples(r)` | bind a resource as a shader-read (sampled) input |
| `.WritesDepth(d)` / `.ReadsDepth(d)` | depth write / depth test without write — `d` may be one face of a cube target, `cube.Face(CubeFace.PositiveX)` |
| `.ReadWrites(r)` | storage read-modify-write (compute) |
| `.ReadsVertex(b)` | read a buffer as a vertex / instance stream |
| `.ReadsIndirect(b)` | read a buffer as draw arguments (counts the GPU wrote, not the CPU) |
| `.Reads(c)` | read a constants buffer (an app-filled uniform) |
| `.Reads(b)` | read a read-only storage buffer / SSBO (an overload of `.Reads`) |
| `.Queue(q)` | assign the pass to a queue — `Queue.AsyncCompute` throws at derive time until multi-queue scheduling lands, rather than pretending an overlap that never happens |

Resolution **`Domain`s** decide where each resource lives: `g.Screen` (native size), `g.Backbuffer`, or a fixed `g.Domain("world", 320, 180)`. A fixed low-res world domain plus a nearest-neighbour upscale is the pixel-art look.

### Feed per-frame data (the engine names no game concepts)

`FrameInputs` carries only `DeltaSeconds` and `Time` — there is no engine `Camera` or `Scene`. View, light, and time-of-day data flow in through neutral `Constants`/`Storage` buffers your passes `.Reads`:

```csharp
// each frame, before engine.Render(...): publish the matrix the "opaque" pass reads
engine.Write(viewProj, camera.ViewProjection);   // the camera helper folds in the clip-space correction
```

(`Camera`, `Frustum`, and `Scene` are app-side helpers in `BinaryVibrance.Kaldra.Concepts` — convenience, not part of the engine.)

### Render a cube depth target (a point light's shadow)

A cube target is six square faces in one image. Each face is rendered by a pass of its own, through a view-projection of its own; a later pass samples the whole cube by direction. The graph clears each face at its first write and refuses a pass that samples the cube before every face is written.

```csharp
var cube  = g.Domain("lantern", 512, 512).DepthCube("lantern.depth", Format.Depth32F);
var faces = new ConstantsHandle[6];
foreach (var face in Enum.GetValues<CubeFace>())
{
    var view = faces[(int)face] = g.Constants<Matrix4x4>($"lantern.{face}");
    g.Pass($"lantern.{face}").Reads(view).WritesDepth(cube.Face(face))
        .Draw(ctx => ctx.Draw(DrawCall.Create(walls, "lantern.depth")));   // a depth-only technique, Cull None
}
g.Pass("light").Samples(cube).Reads(lantern).Writes(lit).Draw(ctx => ctx.FullScreen("light", cube));

// each frame: the six matrices, in the cube layout every backend samples
var projection = new CubeFaceProjection(lanternPosition, near: 0.05f, far: 12f);
foreach (var face in Enum.GetValues<CubeFace>())
    engine.Write(faces[(int)face], projection.ViewProjection(face, engine.ClipSpaceCorrection));
```

In Slang, sample along the offset from the light, and compare with that point's own depth on its face — `DepthConstants.X + DepthConstants.Y / max(|d.x|, |d.y|, |d.z|)` — in a `SamplerCubeShadow` (technique `SampleCompare: DepthCompare.LessOrEqual`) or by hand from a plain `SamplerCube`. A face's view is left-handed, which mirrors a triangle's winding, so draw the faces with `CullMode.None` (or the opposite cull mode on purpose).

A compute pass compares too, for a shadow test over a buffer or a fog grid rather than a screen of fragments. Name the function on the compute technique and read with `SampleCmpLevelZero` (compute has no derivatives); the same works for a 2D shadow map's `Sampler2DShadow`:

```csharp
engine.DefineTechnique("lantern.seen", TechniqueDescriptor.Compute("lantern_seen", sampleCompare: DepthCompare.LessOrEqual));
g.Compute("seen").Samples(cube).Reads(lantern).ReadWrites(seen)
    .Dispatch(ctx => ctx.Dispatch("lantern.seen", groups, default, cubeOnly, seenOnly));
```

```slang
SamplerCubeShadow lanternShadow;
float lit = lanternShadow.SampleCmpLevelZero(d, reference); // d: the offset from the light; reference as above
```

### Keep full-precision floats (`Rg32F`, `Rgba32F`)

`Format.Rg32F` and `Format.Rgba32F` are two- and four-channel 32-bit float colour targets, for values `Rgba16F` rounds too far: world positions, exact accumulations, a pair of exact coordinates. Every backend renders into them, samples them and reads them back bit for bit.

```csharp
var positions = g.Screen.Color("positions", Format.Rgba32F);
g.Pass("positions").Reads(view).Writes(positions).Draw(ctx => ctx.FullScreen("world.positions"));
g.Pass("light").Samples(positions).Writes(lit).Draw(ctx => ctx.FullScreen("light", positions)); // a nearest technique
```

Point-sample them: a technique that reads one leaves `LinearFilter` off. WebGPU filters a 32-bit float only with `float32-filterable` (`EngineCapabilities.Float32Filterable`), and where a device lacks it, a draw or dispatch whose technique is linear and samples one throws. Draw into one with `Blend = None` (WebGPU blends one only with `float32-blendable`), sample a multisampled one never (the graph refuses it: there is no portable resolve), and write `Rg32F`/`Rgba32F` from a fragment shader rather than a compute `RWTexture2D` (WebGPU's read-write storage textures are single-channel).

### Rebuild a world position from depth

Deferred lighting, fog and decals need each pixel's world position, and the depth target already holds it. `Camera.InverseViewProjection` is the inverse of the corrected view-projection the depth was rendered through, and `kaldraWorldFromDepth` turns a pixel's uv and depth back into the world position on every backend (uv row 0 is the top of the target, NDC y = +1 in Kaldra's Y-up clip space; the function and its `KALDRA_UV_TO_CLIP` macro do that flip). The function is in `kaldra_depth.module.slang`, which a shader imports rather than includes, so the shader's own names can't hide the built-ins it calls.

```csharp
var inverse = g.Constants<Matrix4x4>("view.inverse");
g.Pass("fog").Samples(depth).Reads(inverse).Writes(fogged).Draw(ctx => ctx.FullScreen("fog", depth)); // a nearest technique

// each frame
engine.Write(inverse, camera.InverseViewProjection);
```

```slang
import "kaldra_depth.module.slang";

Sampler2D depthMap;
ConstantBuffer<View> view; // float4x4 inverseViewProjection

// in a fullscreen fragment: the interpolated uv. In compute: (pixel + 0.5) / size, and SampleLevel(uv, 0).
float3 world = kaldraWorldFromDepth(view.inverseViewProjection, input.uv, depthMap.Sample(input.uv).r);
```

### Accumulate across frames with atomics

A compute pass that counts, keeps a running minimum or maximum, or sets a flag once, per tile or per cell, scatters its writes: many threads to one element. `g.PersistentBuffer<uint>(name, count)` declares a buffer for that, one allocation every frame in flight shares, zeroed when it is created and never reset by the engine after that (a window resize included). A compute pass `.ReadWrites` it and updates it with atomics; a later pass, raster or compute, `.Reads` it as a read-only structured buffer. The engine derives the barriers between them, and from the last use in one frame to the first in the next.

```csharp
var seen = g.PersistentBuffer<uint>("seen", tileCount);
g.Compute("look").Samples(depth).ReadWrites(seen)
    .Dispatch(ctx => ctx.Dispatch("look", over: depth, groupSize: (8, 8), default, depthOnly, seenOnly));
g.Pass("light").Samples(albedo).Reads(seen).Writes(lit).Draw(ctx => ctx.FullScreen("light", albedo));
```

```slang
RWStructuredBuffer<Atomic<uint>> seen; // in "look"
seen[tile].max(brightness);            // add, min, max, exchange, compareExchange: each returns the value before

StructuredBuffer<uint> seen;           // in "light"
uint remembered = seen[tile];
```

The atomics are on a buffer rather than a texture because WGSL has atomics only on `storage` and `workgroup` variables, never on a storage texture. Keep to 32-bit `uint` or `int` elements, which every backend has atomics for. On WebGPU `compareExchange` becomes WGSL's `atomicCompareExchangeWeak`, which may leave the element unchanged even when it returns the expected value; where that matters, `load()` it again and retry. A `g.Buffer` written by one pass reads the same way in a later one, within its frame.

### Read last frame's image while writing this frame's

Temporal accumulation and temporal antialiasing look up where a surface was last frame, anywhere in the image, while they write this frame's. `g.History(name, format)` declares an image for that, screen-sized, or sized to a domain with `domain.History`. It returns two handles: passes write `Current` and sample `Previous`, which is what they wrote last frame.

```csharp
var bounce = g.History("bounce", Format.Rgba16F);
g.Pass("accumulate").Samples(noisy, bounce.Previous).Writes(bounce.Current)
    .Draw(ctx => ctx.FullScreen("accumulate", noisy, bounce.Previous));
g.Pass("light").Samples(bounce.Current).Writes(lit).Draw(ctx => ctx.FullScreen("light", bounce.Current));
```

`Previous` is undefined on the graph's first frame, and after a window resize unless the history is on a fixed-size domain, so pass the shader a flag telling it to ignore `Previous` then.

### Dispatch over a target's size

A compute pass over a screen-sized target has to cover the target at whatever size the window is this frame. `ctx.Dispatch(technique, over, groupSize, …)` counts the groups from the image's current size (`ctx.SizeOf(handle)`), rounded up, and one group deep per layer (six for a cube, so `SV_DispatchThreadID.z` is the face). It follows the target through a resize; a group count worked out in the graph's build would not.

```csharp
g.Compute("fog").Samples(depth).ReadWrites(fog)
    .Dispatch(ctx => ctx.Dispatch("fog", over: fog, groupSize: (8, 8), default, depthOnly, fogOnly));
```

```slang
RWTexture2D<float> fog;

[shader("compute")]
[numthreads(8, 8, 1)] // as groupSize
void computeMain(uint3 id : SV_DispatchThreadID)
{
	uint width, height;
	fog.GetDimensions(width, height);
	if (id.x >= width || id.y >= height)
		return; // the last row and column of groups overhang a size that isn't a multiple of 8
	// ...
}
```

`over` only sets the extent and binds nothing: pass the target in `storage` or `sampled` as well if the shader uses it. A buffer has no pixel size, and dispatching over one throws.

### Define a technique

A technique names its shader *logically* (each backend resolves its own SPIR-V/DXIL) and states its pipeline intent (blend, cull, vertex layout). The descriptor binding counts are reflected from the shader, so you never hand-count them:

```csharp
engine.DefineTechnique("lit", new TechniqueDescriptor("lit", HasVertexInput: true));

// a richer technique: instanced, back-face culled, drawn from the Transform per-instance layout
engine.DefineTechnique("foliage", new TechniqueDescriptor("foliage",
    HasVertexInput: true,
    Instance: VertexLayout.Transform,
    Cull: CullMode.Back));
```

`TechniqueDescriptor` options:

| Option | Purpose |
|---|---|
| `Shader` | logical shader name; the backend resolves bytecode + reflection |
| `VertexEntry` / `FragmentEntry` | entry-point names (default `vertexMain` / `fragmentMain`) |
| `HasVertexInput` | reads a vertex stream (a mesh) vs fabricating a fullscreen triangle |
| `IsCompute` | a compute technique — one entry point, dispatched not drawn |
| `Layout` | the per-vertex `VertexLayout` (defaults to `MeshStandard`) |
| `Instance` | the per-instance `VertexLayout` (e.g. `Transform`) for instanced draws |
| `Blend` | blend equation (alpha-over, additive, …) — pairs with a `.Blends` pass |
| `Cull` | which faces to discard — `None` / `Back` / `Front` |
| `LinearFilter` | sample inputs with linear vs nearest filtering |
| `Address` | sampler wrap mode — `Clamp` / `Repeat` / … |
| `HasFragmentPush` | a small inline per-pass scalar block (JFA step, exposure rate, …) |

Shaders are authored in **Slang** and compiled offline by the Kaldra shader SDK to SPIR-V (Vulkan), signed DXIL (DirectX 12), WGSL (WebGPU) and Metal Shading Language source (Metal, compiled by the device when a technique is defined).

Clip space is **Y-up** on every backend: NDC y = +1 is the top row of the target, as DirectX 12 and WebGPU define it natively and Vulkan renders it through a negative-height viewport. A camera's view-projection lands there as it is (`Camera.ViewProjection` composes `IEngineClipSpace.ClipSpaceCorrection`, identity on every backend). A shader that builds a clip position by hand — a fullscreen triangle, an overlay in pixels, a uv turned back into clip space — goes through the macros in `kaldra_platform.module.slang` (`KALDRA_FULLSCREEN_POS`, `KALDRA_OVERLAY_POS`, `KALDRA_CLIP_POS`, `KALDRA_CLIP_TO_UV`, `KALDRA_UV_TO_CLIP`), which flip between uv rows and NDC y; see [shader authoring](docs/shader-authoring.md).

### Draw, instance, skin

`ctx.Draw(in DrawCall)` is the unified draw verb. Build a call with `DrawCall.Create(mesh, technique)` or an object initializer, then set what you need: `.Material` (its textures fill the technique's reflected sampler slots), `.SetUniforms(value)` (a per-draw block), or instances — `DrawCall.From(span)` for CPU instances, `DrawCall.Gpu(buffer, count)` for a buffer a compute pass filled. Skinning is `ctx.DispatchSkin(...)` (a compute pre-skin into a `.ReadsVertex` buffer) followed by an ordinary draw of that buffer.

`.Indices = DrawCall.Range(firstIndex, indexCount, baseVertex)` draws one sub-range of a mesh, so a model's primitives can share a single vertex and index buffer instead of becoming a mesh each. The default is the whole mesh.

`.Instances = DrawCall.Indirect(buffer, offset)` takes the counts from a buffer instead of the CPU — the pass declares it `.ReadsIndirect`, and the engine derives the compute→draw hand-off exactly as it does for a compute-filled instance stream. (Count buffers, multi-draw, and GPU culling are not built; this is the verb they would need.)

### Create and release resources between frames

`engine.CreateMesh` / `CreateTexture` upload once and hand back a stable handle; `engine.ReleaseMesh` / `ReleaseTexture` give it back. A release kills the handle at once — drawing, sampling or releasing it again throws and says it was released — and frees the GPU memory once every frame that may still read it has finished, so you can release a texture the frame after its last draw without waiting for the GPU. Ids are never reused, so a stale handle always fails loudly instead of naming whatever came next.

```csharp
// between frames: swap the image a pass samples (the pass reads _image live, as graph closures do)
var previous = _image;
_image = engine.CreateTexture(TextureData.FromRgba8(w, h, pixels, TextureFormat.Rgba8Srgb));
engine.ReleaseTexture(previous); // safe while frames that sampled it are still in flight
```

An image whose content changes but whose size and format don't (a bitmap redrawn every frame, a video frame) is better updated in place: `engine.UpdateTexture(texture, texels)` writes the whole image into the texture it already is, ahead of the next frame, while the frames in flight keep sampling what they had. The handle, every material holding it and every cached binding stay, and a texture updated every frame comes to allocate nothing: the backend reuses the memory its uploads are staged in. The texels must be exactly the texture's size. If it has mips the engine makes them again from the new image, on the CPU, so a picture redrawn every frame is cheaper without (`generateMips: false`).

An image put together from many, such as a sprite sheet, never has to exist whole in your app's memory: make the texture blank and write each picture into its place.

```csharp
var sheet = engine.CreateTexture(4096, 4096, TextureFormat.Rgba8Srgb); // every channel 0
foreach (var sprite in sprites)
	engine.UpdateTexture(sheet, new TextureRegion(sprite.X, sprite.Y, sprite.Width, sprite.Height), sprite.Decode());
```

A region is written the same way at any time, and leaves the rest of the texture as it is. Only a texture without mips takes part of an image: the smaller levels are made from all of it. The texels are taken from the span before the call returns, so one buffer can serve every picture, and however much is written between two frames, the engine keeps only so much of it waiting for the GPU at once. (In a browser, how much waits is up to the browser.)

Two rules keep this honest:
- **Create, update and release between frames, never inside a pass.** A pass callback runs while the frame's commands are recorded; an upload made there only reaches the GPU ahead of the *next* frame, and a release could free what this frame already draws with. All three throw when called from a pass on the render thread (the `*Async` creators stay callable from other threads at any time). A producer that discovers what it needs while drawing resolves it in a step of its own before `engine.Render` — see `UIPainter.Prepare` below.
- **A texture a `Material` holds cannot be released.** A material keeps its textures for as long as it lives — the engine's lifetime — so `ReleaseTexture` throws and names the material. Name a texture you mean to replace in the draw (`Sampled`, a `FullScreen` draw's inputs) or in a draw list, or update it in place.

### Draw tiles and sprites from an array

On a sheet, a tile's neighbour is one texel away, so filtering and mips bleed it in, and a tile can't repeat across a quad. An **array texture** holds many images of one size and picks one by a whole number: each layer has its own edges and its own mips, and nothing of the layer beside it. One draw shows any number of them, since the layer travels with the instance.

```csharp
struct Tile { public Vector2 Place; public uint Picture; }   // where it goes, in tiles, and which layer it shows

// once: cut the sheet you have into 16×16 tiles, a tile to a layer, left to right and then down
var sheet = ImageLoader.Load("tiles.png", TextureFormat.Rgba8Srgb, generateMips: false);
var tiles = engine.CreateTexture(TextureData.FromSheet(sheet, cellWidth: 16, cellHeight: 16));

var corner = new VertexLayout(new VertexAttribute("CORNER", VertexFormat.Float2));
engine.DefineTechnique("tiles", new TechniqueDescriptor("tiles", Layout: corner,
	Instance: new VertexLayout(VertexInputRate.PerInstance, binding: 1,
		new VertexAttribute("PLACE", VertexFormat.Float2), new VertexAttribute("PICTURE", VertexFormat.UInt))));
var square = engine.CreateMesh<Vector2>([new(0, 0), new(1, 0), new(0, 1), new(1, 1)], corner, [0, 1, 2, 2, 1, 3]);
var material = engine.CreateMaterial("tiles", tiles);

// in the graph: every tile on screen in one draw
g.Pass("tiles").Reads(view).Writes(screen).Draw(ctx => ctx.Draw(new DrawCall
{
	Technique = "tiles", Mesh = square, Material = material, Instances = DrawCall.From<Tile>(level.VisibleTiles),
}));
```

```hlsl
// tiles.slang
#include "kaldra_platform.module.slang"

struct View { float4 window; };   // xy: the place at the screen's top left; zw: how many tiles fit across and down
ConstantBuffer<View> view;
Sampler2DArray pictures;

struct VsOut
{
	float4 position : SV_Position;
	float2 uv : TEXCOORD0;
	nointerpolation uint picture : TEXCOORD1;   // a whole number, the same all over the quad
};

[shader("vertex")]
VsOut vertexMain(float2 corner : CORNER, float2 place : PLACE, uint picture : PICTURE)
{
	VsOut output;
	output.position = KALDRA_FULLSCREEN_POS((place + corner - view.window.xy) / view.window.zw);
	output.uv = corner;
	output.picture = picture;
	return output;
}

[shader("fragment")]
float4 fragmentMain(VsOut input) : SV_Target
{
	return pictures.Sample(float3(input.uv, input.picture));
}
```

The other ways to fill one:

- **From files of one size**: `ImageLoader.LoadLayers(paths, format)`, a file to a layer in the order you give them.
- **From images you have**: `TextureData.FromLayers(images)`.
- **A layer at a time**: `engine.CreateTexture(TextureDescriptor.Array(16, 16, layers: 900, format, mips: true))` is blank, and `engine.UpdateTexture(tiles, layer, texels)` writes one layer and its mips and leaves the rest alone. The array never has to exist whole in your app's memory.

An array has one size for all its layers, and a limit to how many: 256 can be counted on everywhere, desktop GPUs have 2048, and `engine.Capabilities.MaxTextureLayers` says. **A sheet is still the better choice** when your pictures come in many sizes (as layers each would take the room of the largest), when there are more of them than layers, or for a UI, whose draw lists sample flat textures only. For a few sizes, make an array for each.

### Sample a volume

A **volume texture** has depth as well, and is filtered across it as it is across the other two: a sample halfway between two slices is half of each. That is what a block of noise, a fog density or a table of colours wants, and what an array never does.

```csharp
var noise = engine.CreateTexture(TextureData.FromVolume(64, 64, 64, texels, TextureFormat.Rgba8Unorm, generateMips: true));
engine.DefineTechnique("cloud", new TechniqueDescriptor("cloud", HasVertexInput: true, LinearFilter: true, Address: SamplerAddress.Repeat));
var cloud = engine.CreateMaterial("cloud", noise);
```

```hlsl
Sampler3D noise;
…
float density = noise.Sample(input.world * 0.1).r;   // all three coordinates count from 0 to 1 across the volume
```

A volume has no mips unless you ask for them, because of the other thing it is used for, a table looked up by value: its coordinates jump from pixel to pixel, which the GPU takes for a texture far away. In a table `n` texels a side, 0 and 1 are the middles of the first and last texels rather than the volume's edges, so look a colour up with `table.SampleLevel(colour * (n - 1) / n + 0.5 / n, 0)` and clamp the sampler.

A texture has to be the shape its shader's sampler declares: `Sampler2D`, `Sampler2DArray`, `SamplerCube` or `Sampler3D`. A material or a draw that gives an array to a `Sampler2D`, or six layers to a `SamplerCube`, throws `TechniqueMismatchException` naming the sampler and the texture, on every backend. How it is built, and what was turned down, is in [the design note](docs/design-notes/array-and-volume-textures.md).

### Grade a finished frame

A pass samples textures you uploaded beside the targets it rendered: name them together in the draw. So the last pass of a frame can look each colour up in a table, dither it with blue noise, or lay a texture over it.

```csharp
var table = engine.CreateTexture(TextureData.FromVolume(32, 32, 32, texels, TextureFormat.Rgba8Unorm));
engine.DefineTechnique("grade", new TechniqueDescriptor("grade", LinearFilter: true));

g.Pass("grade").Samples(lit).Writes(g.Backbuffer)
	.Draw(ctx => ctx.FullScreen("grade", lit, table));
```

```hlsl
Sampler2D frame;   // the first texture the draw names
Sampler3D table;   // the second
…
float3 colour = saturate(frame.Sample(input.uv).rgb);
return table.SampleLevel(colour * 31.0 / 32.0 + 0.5 / 32.0, 0);
```

**The first texture goes to the first sampler the shader declares, the second to the second**, whichever were rendered and whichever uploaded. A dispatch's `sampled` and a draw's `Sampled = [albedo, shadowMap]` work the same way. Declare a target with `.Samples`, as ever; an uploaded texture is declared nowhere, since nothing in the frame writes it. A draw takes its textures from `Sampled` or from a `Material`, not from both.

Name one texture for each sampler. A draw that names too few or too many, one of another shape, or one that was released throws, and says which sampler it was for. To change the table, assign another `Texture` to what the closure reads (a field, say) and release the old one: the next frame has the new one, and the graph isn't rebuilt. All the textures of a technique share its filter and its `Address`, so noise tiled over a frame wants `Address: SamplerAddress.Repeat`. [The design note](docs/design-notes/uploaded-textures-in-passes.md) says why it is built this way.

### Draw a game UI

`BinaryVibrance.Kaldra.UI.Vysara`'s `UIPainter` draws a Vysara host's composited surfaces through `ctx.DrawList`. Each frame, composite the host, then `Prepare` the painter — it uploads any image or glyph-atlas page the UI newly shows, before the frame that samples it, shares it between surfaces, and releases what the UI stopped showing — and draw from a pass:

```csharp
var ui = UIPainter.Create(engine, host);
g.Pass("hud").Blends(screen).Draw(ctx => ui.Draw(ctx, UISurface.Hud));

// each frame, before engine.Render:
host.Tick(dt, time, size);
host.Render();
ui.Prepare();
```

Several hosts can draw in one frame (a HUD plus an in-world panel): each painter keeps its surfaces' geometry under draw-list streams it mints with `engine.AllocateDrawListStream()`, so their surface ids, which every host numbers from zero, never collide. See [`BinaryVibrance.Kaldra.UI.Vysara/README.md`](BinaryVibrance.Kaldra.UI.Vysara/README.md).

Turning Vysara on in the SDK (`<UseVysara>true</UseVysara>`) gives an app Vysara's XAML as well as its runtime: every `.xaml` view in the project compiles into its partial `x:Class`, with typed `x:Name` fields and `InitializeComponent()`. XAML errors fail the build at the view's file and line, and `dotnet watch` hot-reloads an edited view. Folders the project keeps out of its items through `DefaultItemExcludes` (a submodule beneath it, say) stay out of its XAML too.

UI can follow the world two ways. `InWorldPanel` draws a UI tree into a texture on a quad in the scene. `ScreenAnchors` keeps screen-space elements — labels, markers — pinned to world points: each frame it moves them to where the frame's view-projection puts their points, and fades out the ones whose points leave the viewport or go behind the eye. Give the anchors a view of their own, since they change every frame and Vysara recomposites a whole view when anything in it changes:

```csharp
var anchors = ScreenAnchors.Create(engine, host.CreateRoot(new UILayer(1)));
anchors.Add(new TextBlock { Text = "Start" }, startLine, alignment: new(0.5f, 1f), pixelOffset: new(0f, -8f));
g.Pass("labels").Blends(screen).Draw(ctx => ui.Draw(ctx, anchors.View.Surface));

// each frame: lay out, place, composite
host.Tick(dt, time, size);
anchors.Update(camera.ViewProjection, size, dt);
host.Render();
ui.Prepare();
```

The projection under it is plain matrix maths in `BinaryVibrance.Kaldra.Core.Geometry` — `viewProjection.TryProjectToScreen(world, size, engine.ClipSpaceCorrection, out var pixel, out var depth)` — which reads the engine's clip-space correction to put a point on the same pixel on every backend.

### Show a render target in a draw list

A draw list's textures are `TextureRef`s: an engine `Texture`, or a graph texture another pass rendered this frame — a minimap, a portal view, a preview. The pass that submits the list declares the target with `.Samples` like any sampled input, which orders it after the target's producer and makes it readable; a list naming an undeclared target throws `PassBindingException`, and a depth or integer target is refused because a list samples through a filtering float sampler.

```csharp
var map = g.Domain("map", 256, 256).Color("map.color", Format.Rgba8Srgb);
g.Pass("map").Reads(mapViewProj).Writes(map).Draw(ctx => DrawTopDown(ctx));
panel.Textures[1] = map;                                   // TextureRef[], rewritten in place
g.Pass("minimap").Samples(map).Blends(screen).Draw(panel, static (ctx, p) => p.Draw(ctx));
```

A Vysara page shows one the same way: a `HostImageSource` names it by tag, `UIPainter.SetExternalTexture(tag, handle)` binds the tag to the graph texture, and the pass that draws the UI declares it with `.Samples`. The gallery's *UI Live Texture* demo shows a minimap this way, beside a `WriteableBitmap` it redraws on the CPU every frame. The painter writes each change into that bitmap's one texture in place (`engine.UpdateTexture`), so redrawing it every frame allocates nothing. Images read as their sources declare — sRGB decoded before filtering, straight alpha premultiplied after it — exactly as Vysara's software rasterizer reads them. See [`BinaryVibrance.Kaldra.UI.Vysara/README.md`](BinaryVibrance.Kaldra.UI.Vysara/README.md).

### Build & run

```bash
dotnet build BinaryVibrance.Kaldra.slnx                          # build everything
dotnet run   --project samples/HelloTriangle    # a triangle in a window (opens a window, blocks until closed)
dotnet run   --project BinaryVibrance.Kaldra.Tests               # the engine's unit tests (TUnit)
```

The demo gallery, which shows off what the engine draws and holds the GPU golden-image and cross-backend parity tests,
is its own repository: [Kaldra.Gallery](https://github.com/AtomicBlom/Kaldra.Gallery), built on a checkout of this one.

Android builds from the same app source, with the `android` workload installed: `samples/HelloUI` targets both `net11.0` (a desktop exe) and `net11.0-android` (an APK on CoreCLR, Vulkan 1.3, Vysara with touch). `dotnet build samples/HelloUI -f net11.0-android -t:Run` installs and starts it on a connected device; [`samples/HelloUI/README.md`](samples/HelloUI/README.md) has the rest. The Android projects live in `BinaryVibrance.Kaldra.Android.slnx`, so `BinaryVibrance.Kaldra.slnx` never needs the workload.

On Android, each finger is a touch contact as on Windows and in the browser (a pen is a pointer), a keyboard sends keys and text as on the desktop, the system's Back arrives as Escape (the app decides whether to leave), a mouse's buttons and a pen's barrel buttons are their own, and game controllers are pads with rumble. The on-screen keyboard opens while an input layer asks for text (`InputContext.RequestTextInput`, which Vysara's layer does while a `TextBox` has focus); its height reaches the app as `KaldraApplication.InputPaneHeight`, and in Vysara `UIRoot.InputPaneHeight` plus `vysara:InputPane.AvoidsKeyboard="True"` on an element arranges that element clear of it, while a `ScrollViewer` keeps its focused field in view and pans by touch.

iPhone and iPad build from the same app source on a Mac with the `ios` workload: `samples/HelloTriangle` and `samples/HelloUI` build for iOS with `-p:KaldraTriangleIOS=true` and `-p:KaldraHelloUIIOS=true` (`net11.0-ios`, the Metal backend, hosted by `BinaryVibrance.Kaldra.Hosting.iOS`), and [`BinaryVibrance.Kaldra.Hosting.iOS/README.md`](BinaryVibrance.Kaldra.Hosting.iOS/README.md) has the rest. The iOS host lives in `BinaryVibrance.Kaldra.iOS.slnx`, so `BinaryVibrance.Kaldra.slnx` never needs the workload. On an iPhone or iPad each finger is a touch contact and the Apple Pencil is a pen pointer, as on Android. The on-screen keyboard follows the same contract: it comes up while an input layer asks for text and goes when it stops, a tap brings it back if the user put it away, and how much of the bottom of the view it covers reaches the app as `KaldraApplication.InputPaneHeight` (none for an iPad keyboard floating over the middle of the screen). Marked text from Chinese and Japanese input methods reaches the app as it's typed, as Android's composing text does. A hardware keyboard sends keys and text as on the desktop, whether or not a text field has focus, without bringing the on-screen keyboard up; each keystroke reaches the app once, and while an input method is composing the keys are its own. HelloUI's `TextBox` is where to try both keyboards; [`samples/HelloUI/README.md`](samples/HelloUI/README.md) says how.

What a game needs on every host:
- **Content.** List the files as `<KaldraContent Include="Content\**" />` and read them with `KaldraApplication.OpenContent`/`ReadContent`/`ReadContentAsync("levels/1.json")`. The SDK packs them as a `content` folder beside a desktop exe, as an APK's assets, and as a `content` folder beside a browser app's page. A browser can only fetch files, so its host fetches them all before `LoadContent`. Give an item `Load="OnDemand"` to leave it until `ReadContentAsync` reads it.
- **Suspend and resume.** `OnSuspending` runs when the app leaves the screen (minimized, backgrounded, the phone locked). A phone may end the app after it without another call, so save there. `OnResumed` runs as it comes back.
- **Safe area.** `KaldraApplication.SafeAreaInsets` is how far a phone's camera cutout reaches in from each edge, and in the browser its gesture bar and rounded corners too (the page's `env(safe-area-inset-*)`, which the default page reports by running under them with `viewport-fit=cover`; its canvas fills what is on screen between the browser's own bars, `100dvh`). In Vysara, `UIRoot.SafeAreaInsets` plus `vysara:SafeArea.Edges="All"` keeps an element's content clear of it while a background runs to the edges.
- **Fullscreen.** No phone browser has a menu item for it, so the page asks: `KaldraApplication.CanFullscreen`, `IsFullscreen` and `SetFullscreen(bool)`, called from the input that asked, as the browser requires. Fullscreen arrives a moment later as a resize, and the player can leave it alone (Esc, Back), so read `IsFullscreen` rather than remembering. The Android host is always fullscreen, so it doesn't offer it.
- **A window, borderless or fullscreen.** `KaldraApplication.WindowModes` lists what there is to offer the player: all three on the desktop (but for Wayland, where no app can put its window over the screen, so borderless isn't among them), a page or fullscreen in a browser that lets the page ask, and nothing on a phone. `SetWindowMode(WindowMode.Borderless)` changes it between two frames, on the screen that the window is on (Wayland doesn't tell an app which of several that is, so there it can be another), and arrives as a resize. An ordinary window comes back where it was, and one that fills a screen that is then unplugged fills another. `AppOptions.WindowMode` is how the desktop's window opens, so an app that keeps the player's choice sets it there, and no other window is seen first.
- **Mouse look.** `SetPointerLocked(true)` hides the mouse and holds it to the app while `Input.PointerDelta` goes on reading its movement, on the desktop and in the browser (`CanLockPointer`). The browser wants it asked from the player's input, gives it a moment later, and lets Esc take it back, so read `IsPointerLocked` rather than remembering.

An app is a `KaldraApplication` on the desktop host: every run is interactive. Deterministic, headless rendering verification is in-process, offscreen (`BinaryVibrance.Kaldra.Tests`, and the gallery's golden-image and parity tests). An offscreen engine created with `EngineSettings.HdrOutput` renders to half-float scRGB, as an HDR swapchain would, so HDR output can be rendered and captured to EXR on a machine with no HDR display. `Scripts/Verification/` has `colorcount.ps1` (did anything render?) and `diff.ps1` (pixel diff + heatmap) for ad-hoc PNG inspection.

**Audio** is not the engine's: [Sirrow](https://github.com/AtomicBlom/Sirrow) is a low-latency mixer and software synthesis for any .NET app, and [SirrowStudio](https://github.com/AtomicBlom/SirrowStudio) is where a game's music is written. An app takes both beside the engine and wires them together itself.

## Packages

| Package | Role |
|---|---|
| `Kaldra` | Describe layer — `GraphBuilder`, resource handles, `Domain`, technique & vertex-layout builders, `Material`, neutral draw-list types |
| `BinaryVibrance.Kaldra.Graph` | Execute layer — scheduling, barrier/layout/aliasing derivation (backend-neutral) |
| `BinaryVibrance.Kaldra.Assets` | Neutral image (StbImageSharp) + glTF (SharpGLTF) loaders |
| `BinaryVibrance.Kaldra.Backend.Vulkan` | Vulkan 1.3 backend |
| `BinaryVibrance.Kaldra.Backend.DirectX12` | DirectX 12 backend |
| `BinaryVibrance.Kaldra.Backend.WebGPU` | WebGPU backend (browser) |
| `BinaryVibrance.Kaldra.Backend.Metal` | Metal backend (iPhone, iPad) |
| `BinaryVibrance.Kaldra.Concepts` | App-side helpers — `Camera`, `Frustum`, `Scene`. Not part of the engine |
| `BinaryVibrance.Kaldra.Input` | Neutral input: actions, bindings, layered event routing |
| `BinaryVibrance.Kaldra.Hosting.Desktop` | Desktop host — window, surface, frame loop, CLI flags; gamepads through SDL 3, fetched by the build |
| `BinaryVibrance.Kaldra.Hosting.Web` | Browser host, paired with the WebGPU backend |
| `BinaryVibrance.Kaldra.Hosting.Android` | Android host — a `KaldraActivity` with a Vulkan surface, Choreographer-paced frames, touch, keyboard and on-screen keyboard, mouse, game controllers |
| `BinaryVibrance.Kaldra.UI.Vysara` | Vysara XAML-UI integration (via the neutral draw-list verb) |
| `BinaryVibrance.Kaldra.UI.ImGui` | Dear ImGui integration |
| `BinaryVibrance.Kaldra.Sdk` | MSBuild SDK — reference this from a game project |


Consuming Kaldra selects backends through the SDK:

```xml
<PackageReference Include="BinaryVibrance.Kaldra.Sdk" Version="0.1.0-preview.1" />
```
```xml
<UseVulkan>true</UseVulkan>
<UseDirectX12>false</UseDirectX12>
<UseVysara>true</UseVysara>   <!-- Vysara's runtime, its Kaldra bridge, and XAML views -->
```

## Architecture

Three layers, kept strictly separate — `app → {backends} → Graph → Core`:

- **Describe** (`BinaryVibrance.Kaldra.Core`) — immutable, hashable, fluent builders; the only layer authored against directly.
- **Execute** (`BinaryVibrance.Kaldra.Graph`) — derives barriers, layout transitions, and aliasing; backend-neutral, no graphics-API types.
- **Bake + record** (the backends) — the marshaling seam: native structs, cached pipelines, real GPU work.

`BinaryVibrance.Kaldra.Core` and `BinaryVibrance.Kaldra.Graph` carry no Vulkan/DX12/Silk.NET reference — that isolation is what keeps the engine backend-portable (and is what let the WebGPU and Metal backends join without touching authoring code). See [`Planning.md`](Planning.md) for the design rationale, the Pillars of Design, and the roadmap.

## Links

- [GitHub](https://github.com/AtomicBlom/Kaldra)
- [Design bible & roadmap](Planning.md) · [UI track](https://github.com/AtomicBlom/Vysara/blob/main/Planning.md)
- Guides: [getting started](docs/getting-started.md) · [API vocabulary](docs/api-vocabulary.md) · [shader authoring](docs/shader-authoring.md) · [architecture](docs/architecture.md) · [porting from OpenGL](docs/porting-from-opengl.md)
- [Kaldra.Gallery](https://github.com/AtomicBlom/Kaldra.Gallery): the demos, the effect cookbook, and the golden-image, WARP and WebGPU parity tests
- [Sirrow](https://github.com/AtomicBlom/Sirrow) (audio) and [SirrowStudio](https://github.com/AtomicBlom/SirrowStudio) (writing music)

## Licence

MIT ([`LICENSE`](LICENSE)).
