# Shader authoring

The Slang-side contract: what a shader must declare so Kaldra's backends can bind it, and why the rules are what they are.

[`api-vocabulary.md`](api-vocabulary.md) documents the C# surface. This is the other half — the part written in `.slang` — and until now it lived only in backend source comments, which is a poor place for a contract app authors have to satisfy.

One source compiles to **SPIR-V** (Vulkan), **signed DXIL** (DirectX 12), **WGSL** (WebGPU), and **Metal Shading Language** (Metal). The targets number their bindings differently, so a shader numbers none of them: Slang does, per target, and each backend binds by what that target's reflection says (§2). What the targets still disagree about is quarantined in one file — `BinaryVibrance.Kaldra.Shaders/Shaders/kaldra_platform.module.slang` — behind a macro, and the same file holds the clip-space helpers every shader that builds a clip position by hand should use.

---

## 1. The platform macros

`#include "kaldra_platform.module.slang"` first, then use these instead of writing a target conditional or a clip-space mapping yourself.

| Macro | Purpose |
|---|---|
| `KALDRA_PUSH_CONSTANT` | Marks the small inline scalar block. `[[vk::push_constant]]` for SPIR-V/DXIL; lowers to an ordinary `uniform` for WGSL, which has no push constants, and for Metal, which has none either, marked so the Metal backend can find it (§10). |
| `KALDRA_FULLSCREEN_POS(uv)` | Clip position for a fullscreen triangle fabricated from `SV_VertexID`, given its 0..2 uv (uv row 0 at the top). |
| `KALDRA_CLIP_POS(xy)` | Clip position for a position authored in −1..1 with y running down the target, the way a uv does (−1 the top row) — the same job as above for a shader that isn't fullscreen-shaped. |
| `KALDRA_OVERLAY_POS(px, scale, translate)` | Clip position for a 2D overlay/UI vertex in surface pixels (top-left origin), given the pixel→−1..1 push `(2/w, 2/h, −1, −1)`. |
| `KALDRA_CLIP_TO_UV(clip)` | Screen uv (0..1, top-left origin) of a clip-space position, for reprojecting a world point to sample a G-buffer there. |
| `KALDRA_UV_TO_CLIP(uv, depth)` | Its inverse: the clip-space position of a screen uv at a depth read from a depth target, for rebuilding a pixel's position from depth. Multiply by the inverse view-projection and divide by `w`. |

Only `KALDRA_PUSH_CONSTANT` differs between targets. The rest are the same on every backend, and exist because of **NDC-Y**: Kaldra's clip space is **Y-up** everywhere — NDC y = +1 is the top row of the target and −1 the bottom, as DirectX 12 and WebGPU define it natively and Vulkan renders it through a negative-height viewport. Texels, pixels and uvs run the other way, row 0 first, so going between them and clip space flips Y. A shader that goes through the camera never notices: `Camera.ViewProjection` maps a right-handed, +Y-up view straight into that clip space. A shader that builds clip space *directly* — from `SV_VertexID`, from surface pixels, or from a uv — does the flip itself, and these macros are where it lives.

The two uv macros are the same flip from the other side: uv row 0 is NDC y = +1, so turning clip space into a uv, or a uv back into clip space, negates Y.

> **Hand-written clip positions break.** `uv * 2 - 1` or `pixel * (2 / size) - 1`, written straight into `SV_Position`, puts row 0 at the bottom of the target and renders the image upside down, on every backend. Use the macro.

The use `KALDRA_UV_TO_CLIP` exists for is a function, and it lives beside the header in a module of its own, `kaldra_depth.module.slang`, which a shader imports:

```slang
import "kaldra_depth.module.slang";

// World position of a pixel from the depth target it was rendered into. inverseViewProjection is
// Camera.InverseViewProjection, the inverse of the view-projection the depth was rendered through.
float3 kaldraWorldFromDepth(float4x4 inverseViewProjection, float2 uv, float depth);
```

**Functions are imported, never included.** `#include` pastes a file into the shader, so a function in an included file is compiled in the shader's own scope, where the shader's names hide the built-ins the function calls: a shader with a `ConstantBuffer` named `mul` turns the function's `mul(...)` into a call on that buffer, and fails to compile. An imported module resolves its names in its own scope, and still sees the compile's defines (`KALDRA_WGSL` and `KALDRA_METAL` among them). That is why `kaldra_platform.module.slang` holds macros only. Import a module by its file name, in quotes: the unquoted `import kaldra_depth;` looks for `kaldra_depth.slang`. The `.module.slang` suffix is what keeps a shared file from being compiled as a shader of its own, and what makes editing it recompile the shaders that use it.

The uv is the pixel's centre, top-left origin: what a fullscreen pass interpolates from `KALDRA_FULLSCREEN_POS`, or `(pixel + 0.5) / size` in compute. Read the depth with a nearest technique (`depthMap.Sample(uv).r`, or `SampleLevel(uv, 0)` in compute); depth runs 0..1 on every backend, so it needs no conversion.

```slang
import "kaldra_depth.module.slang";

Sampler2D depthMap;
ConstantBuffer<View> view; // float4x4 inverseViewProjection, from Camera.InverseViewProjection

float4 fragmentMain(VsOut input) : SV_Target
{
	float3 world = kaldraWorldFromDepth(view.inverseViewProjection, input.uv, depthMap.Sample(input.uv).r);
	...
}
```

> **Invariant:** `kaldra_platform.module.slang` is the only shader in the repository containing an `#ifdef KALDRA_WGSL` or a `KALDRA_METAL` conditional. If you find yourself writing one, the macro you need is missing — add it there rather than branching in place. `grep -rlE "KALDRA_(WGSL|METAL)" --include=*.slang` should return exactly that one file.

---

## 2. Declaration order is the only numbering

A shader declares its resources and gives them no numbers:

```hlsl
Sampler2D albedoTex;
ConstantBuffer<ViewProj> view;
ConstantBuffer<PerDraw>  draw;
```

Slang numbers them for each target in declaration order: SPIR-V bindings in one list, D3D registers per kind (`t`, `s`, `b` and `u` counted apart, a `Sampler2D` taking a `t` and an `s`), WGSL bindings in one list (a `Sampler2D` taking two). Every stage of a module gets the same numbers, and a `Sampler2DArray`, a `SamplerCube` or a `Sampler3D` counts as a `Sampler2D` does. The build writes each target's numbers to its own reflection sidecar, and each backend binds by its own:

| Target | Sidecar | The backend binds |
|---|---|---|
| SPIR-V | `<name>.json` | each descriptor at its reflected binding (§3) |
| DXIL | `<name>.dxil.json` | each root parameter at its reflected register (§4) |
| WGSL | `<name>.wgsl.json` | each bind-group entry at its reflected binding (§6) |
| Metal | `<name>.metal.json` | each texture, sampler and buffer at its reflected index (§10) |

What a shader does state is **order**. What a draw or dispatch is given fills a technique's slots kind by kind in declaration order: the `k`-th texture it names goes to the `k`-th sampler declared, whatever its shape and whether the graph rendered it or the app uploaded it, its `k`-th storage buffer to the `k`-th buffer, and its uniform slots are filled as §5 says. So a module that every lit shader includes declares its resources before the shader's own, and they come first in every pass that draws with it.

A fragment shader's outputs go by the pass's order too: `SV_Target0` is the first image the pass names, across its `.Writes` and `.Blends` calls in the order they are made, `SV_Target1` the second. The order the graph declared the images in doesn't come into it.

**A sampler's shape is checked against its texture.** `Sampler2D` takes a flat texture or a graph's target, `Sampler2DArray` an array, `SamplerCube` a cube and `Sampler3D` a volume. Any other pairing throws, naming the sampler and the texture, rather than drawing black. So does a sampler that is given no texture, one more texture than there are samplers, and an uploaded texture for a `Sampler2DShadow`, which reads depth. A sampler the shader declares and never reads still takes one: reflection doesn't say which are read. No Kaldra texture fills a `SamplerCubeArray`, a `Sampler1D` or a `Sampler2DMS`, so `DefineTechnique` refuses a shader that declares one.

**An array's layer is the third coordinate, a whole number.** `tiles.Sample(float3(uv, layer))` reads one layer, and never its neighbours. Carry the layer from the vertex stage as `nointerpolation uint`: interpolated, a layer that is the same at all three corners can arrive as 6.9999998, which Vulkan and DirectX 12 round to layer 7 and WebGPU and Metal cut off to 6. Give it to the instance as `VertexFormat.UInt`. A layer past the last reads the last, on every backend and without a word. A volume's third coordinate is 0..1 and filtered like the other two.

**Don't ask a `Sampler2DArray` for its size.** `GetDimensions` on one compiles to wrong code for WebGPU and Metal. Pass the count in a constant buffer.

Don't write `[[vk::binding]]` or `: register(...)` yourself. They buy nothing, since every backend binds by whatever its reflection reports, and a register survives into the WGSL compile, where it becomes that parameter's WGSL binding (warning 39029) and registers of different kinds (`b1` and `t1`) collide.

---

## 3. Vulkan: one descriptor set, at reflected bindings

Everything lands in **set 0**, and `VulkanTechnique.CreateSetLayout` builds one entry per parameter **at the binding reflection gives it**, with the descriptor type its reflected shape implies and a descriptor count from its reflected slot span.

**No two parameters may claim the same slot** — an arrayed binding claims all of its. `ShaderLayoutParityTests` asserts it over every shipped sidecar, so a collision fails the suite rather than the picture.

---

## 4. DirectX 12: a root signature at reflected registers

The root signature is, in order: an optional 32-bit root-constants block, then one root CBV per reflected constant buffer, then an optional SRV descriptor table and a sampler table, each with a range per sampled input, then any storage-buffer root SRVs (a compute technique's read-write storage goes in a UAV table, or a root UAV for a raw buffer). Each is built at the register the DXIL sidecar gives its parameter (`DirectX12Registers`), one descriptor range per texture, so the registers need not be contiguous.

The sampler table is the same for every technique: it starts at one small heap of every sampler a technique can ask for (`DirectX12SamplerHeap`), and each range names its sampler's place there. There are no static samplers. NVIDIA's driver keeps those in a compiled pipeline as their places among the static samplers the process has made, so a pipeline from the persistent cache would read through another technique's.

The root-constants block is the shader's `KALDRA_PUSH_CONSTANT` block, which D3D lays out as an ordinary constant buffer in declaration order: the backend finds it as the one constant buffer the SPIR-V sidecar doesn't list as a descriptor. A technique with root constants and no push block puts them after the shader's last constant buffer, where they overlap nothing.

---

## 5. Uniform slots are filled in a defined order

A technique's uniform buffers are filled, slot 0 upward:

1. the slot reflection identifies as the **per-material parameter block**, if the shader declares one (§7)
2. then the pass's `.Reads(...)` constants, **in declaration order**
3. then the per-draw block (`DrawCall.Uniforms` / `SetUniforms`)

So a pass declaring `.Reads(viewProj)` and a draw supplying a per-draw block gives the shader two constant buffers, view-projection first. Adding a second `.Reads` inserts it before the per-draw block — the per-draw block is always last.

A compute dispatch fills its constant buffers from the pass's `.Reads(...)` alone, in declaration order: it has no per-draw block, and its push rides only the scalar block (§9), never a uniform slot. On DirectX 12 they are root CBVs as a draw's are. A compute technique that declares more constant buffers than its pass reads throws at dispatch on every backend, rather than dispatching with a slot unbound. The Particles demo's fountain (`particle_fountain.slang`) reads its shape this way.

A compute technique reads app-written storage the same way: each read-only `StructuredBuffer<T>` it declares takes the pass's `.Reads(storage)` in declaration order, while each `RWStructuredBuffer<T>` takes the dispatch's own storage. Declare the read-write buffers first and the read-only after them. A compute technique declaring more read-only buffers than its pass reads throws at dispatch on every backend, as does a dispatch supplying a different number of read-write buffers, or of storage images, than the technique declares: a surplus would be bound nowhere, a shortfall would leave a slot unbound. The Storage Scatter demo (`storage_scatter.slang`) expands a density map written once into a field of sparks this way.

A buffer the GPU produced (`g.Buffer` or `g.PersistentBuffer`, written by an earlier dispatch) is read the same way: the pass `.Reads(buffer)` it, and the shader declares a read-only `StructuredBuffer<T>`, in a raster technique or a compute one. It takes its read-only slot in the order the pass reads it, among any `g.Storage` the pass reads, and the engine derives the barrier from the compute that wrote it. A dispatch that writes the buffer passes it in its own storage list instead, which fills the `RWStructuredBuffer<T>` slots.

**Atomics.** A compute technique updates a buffer many threads write at once through `RWStructuredBuffer<Atomic<uint>>` (or `Atomic<int>`): `add`, `min`, `max`, `exchange` and `compareExchange`, each returning the value before. Slang lowers these to SPIR-V atomics, HLSL `Interlocked*` and WGSL `atomic*`, and the plain `InterlockedAdd(buffer[i], …)` spelling does not compile for WGSL, so use `Atomic<T>`. A reader may declare the same buffer `StructuredBuffer<uint>`: the layout is the same. Atomics are on buffers, not textures: WGSL has atomics only on `storage` and `workgroup` variables, never on a storage texture. Keep to 32-bit integers, the atomics every backend has. On WebGPU `compareExchange` becomes WGSL's `atomicCompareExchangeWeak`, which may leave the element unchanged even when it returns the expected value; where that matters, `load()` the element again and retry.

The binding is **positional, never by name**, for draws and dispatches alike: a technique's `k`-th storage buffer (in binding order; a compute technique's `k`-th read-only one) takes the `k`-th storage buffer its pass `.Reads`. A technique that reads only some of a pass's buffers must declare them in the order the pass reads them, from its first: one declaring only the pass's second gets its first. Each slot's reflected element size is held to the size of the buffer it lands on (the `T` of `g.Storage<T>`, packed or padded to the element's std430 alignment), and a mismatch throws at the draw or dispatch naming both, which catches that mistake wherever the two element types differ in size.

---

## 6. WebGPU: bind groups from the WGSL

Slang assigns WGSL bindings in declaration order, a combined `Sampler2D` taking **two** (texture + sampler), and the WebGPU backend recovers the real assignments from the emitted WGSL and its sidecar. A bind group's layout also fixes each texture's dimension, which it reads from the WGSL too (`texture_2d_array`, `texture_3d`, `texture_cube`).

The four sidecars are *different index spaces for the same source*. A `ShaderReflection` records which one it holds, and building a Vulkan or DirectX 12 layout from a WGSL reflection throws rather than producing a layout that looks plausible and binds the wrong things.

Consequences worth knowing: WGSL has no push constants (`KALDRA_PUSH_CONSTANT` becomes a uniform), and vertex-input locations may be permuted relative to stream order, which is why the backend parses them rather than assuming. And WGSL lets `Sample` choose its own mip level only where every pixel makes the call: inside an `if` that depends on the pixel, use `SampleLevel` or `SampleGrad`, or sample first and choose afterwards.

Don't pass a vertex-input struct whole to a function, unless the function is `[ForceInline]`: Slang then gives every field of the struct `@location(0)` in the WGSL, and the browser refuses the shader. Pass the fields.

---

## 7. The per-material parameter block

A shader opts into per-material parameters by declaring a constant buffer under the reserved name **`kaldraMaterial`**:

```hlsl
struct KaldraMaterial
{
    float4 baseColor;
    float4 emissive;
    float4 metallicRoughness;
};

ConstantBuffer<KaldraMaterial> kaldraMaterial;
```

Reflection reports which uniform slot it is and how many bytes it occupies; the engine stages a material's bytes into that slot on every draw using it. Convention is to declare it last, but nothing depends on that — it binds at whatever slot reflection reports.

**Lay the struct out in 16-byte-aligned rows.** HLSL constant-buffer packing and WGSL uniform layout agree on `float4` and disagree on tighter shapes, so a bare `float3` or a trailing `float` lands at different offsets on different backends. Pack loose scalars into a `float4` instead.

The engine has no opinion about what the bytes mean — `GltfMaterialFactors` in `BinaryVibrance.Kaldra.Assets` is one possible shape, not a privileged one.

---

## 8. Entry points

Name them `vertexMain` / `fragmentMain` / `computeMain` and mark them with `[shader("vertex")]`, `[shader("fragment")]`, `[shader("compute")]`. The build detects the stages from those attributes; the SDK errors if a declared entry name isn't found.

A compute technique states its entry once via `TechniqueDescriptor.Compute("shader")` (with `sampleCompare:` when it reads a depth target by comparison, through `SampleCmpLevelZero`, since compute has no derivatives for `SampleCmp`). What the compiled artifact ends up calling that entry internally is the backend's problem — Vulkan resolves the real SPIR-V entry from the module, so a toolchain that renames the sole entry to `main` is handled without the author knowing.

**Depth output goes out in a struct.** A fragment entry that writes depth returns it as a field, not as the function's own semantic:

```slang
struct DepthOut
{
	float depth : SV_Depth;   // or SV_DepthGreaterEqual / SV_DepthLessEqual
};

[shader("fragment")]
DepthOut fragmentMain(VsOut input) { … }
```

`float fragmentMain(VsOut input) : SV_Depth` is fine on SPIR-V and DXIL, but Slang's Metal target writes a bare depth return to colour 0, so the depth never lands. The Metal backend refuses such a shader at `DefineTechnique` rather than draw without it.

**Variants.** One source compiled again with macros defined, under a name of its own, is a `KaldraSlangVariant`, not a second file that defines the macro and includes the first:

```xml
<ItemGroup>
  <KaldraSlangVariant Include="Shaders\terrain.slang;Shaders\car.slang" Suffix="_cast" Defines="CAST" />
</ItemGroup>
```

That makes `terrain_cast` and `car_cast` beside `terrain` and `car`, on every backend, each a shader of its own that a `TechniqueDescriptor` names (`Defines` takes a list, `A;B=2`). The stages are found by scanning the source, as an entry's are, and the scan doesn't see `#ifdef`: a variant that compiles a stage out names the stages it keeps with `Stages="vertex"` on the item. Declare variants before the SDK's targets are imported, so the IDE's up-to-date check sees their outputs.

---

## 9. Where scalar parameters actually go

`ctx.FullScreen(technique, push, …)` and `ctx.Dispatch(technique, groups, push, …)` take a `ReadOnlySpan<float>`. Where it lands depends on what the technique declared:

| The shader declares | The span goes to | Bound |
|---|---|---|
| `KALDRA_PUSH_CONSTANT` block (`HasFragmentPush: true`) | push constants / root constants | **16 floats** — the block's fixed size |
| a descriptor-bound `ConstantBuffer<T>` instead | the next free uniform slot, via the per-frame ring | **that buffer's declared size** (CSM's is 68 floats wide, and it pushes 68) |

A technique has one or the other, so the same bytes are offered to both channels and the technique's binding model takes whichever it declares.

The uniform route is not uncapped: it is a real buffer, but a buffer of the size the shader declared, and reflection reports that size. Pushing more than the target holds is an error, on either route — as is pushing when the technique declares no block *and* the pass's `.Reads` have already filled every constant buffer it reflects, which leaves the bytes nowhere to go. All three cases used to be silent (truncated, or dropped entirely); they now throw `TechniqueMismatchException` naming the pass, the technique, and both counts.

One thing the check cannot do: a constant buffer's reflected size includes padding to its 16-byte rows, so a push that *fits* is not thereby laid out the way the shader reads it. Getting the size right does not excuse §7's advice about packing loose scalars into a `float4`.

## 10. Metal: indices from the Metal source

Slang compiles the module to Metal Shading Language source, which the device compiles when a technique is defined, so building an app needs no Mac. Metal numbers textures, samplers and buffers each from 0, and Slang gives every entry point the module's whole parameter list at the same indices, so one set of indices serves the vertex, fragment and compute stages alike. A combined `Sampler2D` takes a texture index and a sampler index.

Metal has no push constants either. Under `KALDRA_METAL`, `KALDRA_PUSH_CONSTANT` is a `uniform` carrying a `KaldraPushConstant` attribute, which the sidecar reports; Slang gathers it into a `GlobalParams` buffer, and the backend reads that buffer's index from the source. Any other bare global uniform would land in the same buffer, so the backend refuses one when the technique is defined.

A texture read by comparison (`Sampler2DShadow`, `SamplerCubeShadow` and their arrays) comes out as a `depth2d` or `depthcube`, which is how the backend knows what a `SampleCompare` technique compares. Vertex inputs keep the `[[vk::location(n)]]` their author gave them, as `[[attribute(n)]]`, and the backend matches them to the technique's streams as the other backends do. `MetalBindingModelTests` holds every test shader's Metal bindings, comparison reads, entry points, threadgroup sizes and vertex inputs to its SPIR-V's.