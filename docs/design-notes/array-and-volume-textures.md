# Array and volume textures

How Kaldra holds a texture that is more than one flat image: what an app writes, what the engine checks, and what was turned down on the way. It covers textures an app uploads and a shader samples. Arrays and volumes that a graph *renders into* are a separate piece of work (see [What is left out](#what-is-left-out)).

## Two different things

They are both "a stack of images", and that is where the likeness ends.

An **array** (`Sampler2DArray`) is many images of one size, picked by a whole number. Layer 4 is never mixed with layer 5. Each layer has its own edges, so it repeats and clamps by itself, and its own mips, which contain nothing of its neighbours. That is what a tile set or a set of sprites wants, and what a sheet can't give: on a sheet a tile's neighbour is one texel away, so linear filtering and mips bleed it in, and a tile can't repeat across a quad.

A **volume** (`Sampler3D`) is one image with a third axis. It is filtered along that axis as it is along the other two, so a sample halfway between two slices is half of each. That is what a colour-grading table, a block of noise or a fog density wants.

Holding one as the other works until the first sample between two layers, and is then wrong for good. So the two are separate shapes everywhere below, and nothing converts one into the other.

## Shape

`TextureShape` says what a texture is: `Flat`, `Array`, `Cube` or `Volume`. It replaces a boolean (`IsCube`), a count derived from it, and a `layers == 6` in three backends that would have made a cube of any array of six.

`TextureDescriptor` is everything about a texture but its texels: shape, size, format, and whether it has mips. It is made only through one factory per shape, so it can't describe a flat texture with four layers or a cube that isn't square:

```csharp
TextureDescriptor.Flat(width, height, format, mips)
TextureDescriptor.Array(width, height, layers, format, mips)
TextureDescriptor.Cube(size, format, mips)
TextureDescriptor.Volume(width, height, depth, format, mips)
```

`TextureData` is a descriptor and its texels. The `Texture` handle carries the shape, the layers and the depth beside its width and height, so an app can loop over the layers of what it holds and the engine can check a handle without asking a backend.

**Turned down:**

- **Another flag** (`IsArray`, `IsVolume` beside `IsCube`). Four booleans have sixteen states and four are real.
- **A handle type per shape** (`TextureArray`, `VolumeTexture`). The compiler would catch a volume passed for an array, but not the mistake that matters, a texture that disagrees with the *shader*, which is only known from reflection. It would also mean a copy of create, update and release for each type, and a `Material` that takes a mixed list needs a common base anyway.
- **One `depthOrLayers` count**, as WebGPU and DirectX 12 have. A layer count doesn't shrink down the mip chain and a depth does, so every use of the number would have to ask which it was.

## Filling

There are three ways, and each works for every shape.

**Whole**, from `TextureData`. An array is made of images (`TextureData.FromLayers(images)`), because images are what people have: each is an ordinary flat `TextureData`, from a file or from code, and the array takes their levels as they are. A sheet is cut into cells by `TextureData.FromSheet(sheet, cellWidth, cellHeight, …)`. A volume is `FromVolume`, a cube is `FromCubeFaces`.

From files, `ImageLoader.LoadLayers(paths, format)` decodes one to a layer. It takes the paths and not a folder, because the order is what numbers the layers, and a folder's order (`tile10` before `tile2`, or whatever the disk returns) would renumber an app's tiles when a file was added. A sheet needs nothing of its own there: it is `FromSheet` of an image loaded as any other.

**Blank**, from a descriptor alone, every channel 0. This is the way to fill something big: an array of 2,000 tiles never has to exist whole in the app's memory.

**In part**, with `UpdateTexture`. A `TextureRegion` is a box: a rectangle, plus the first layer (or face, or slice) as `Z` and how many as `Depth`. It has defaults of 0 and 1, so a rectangle of a flat texture is written as it was. The texels are packed rows, then images, first to last. `UpdateTexture(texture, layer, texels)` is short for one whole layer, the commonest case.

All of it goes through the staging blocks flat textures use: at most 4 MB at a time, reused from update to update. A layer is copied as if it were a flat image, so an array's size never decides how much is staged at once.

### Updating a texture that has mips

A smaller level is made from the one above it, so changing the base has to change the rest. The engine does that. **A texture with mips is updated one whole image at a time** (a flat texture, any whole layers of an array, whole faces of a cube, or a whole volume), and the levels below are made from it by the filter that `TextureData` uses. A layer written into a blank array is byte for byte the layer that creating the array whole would have given.

A smaller region of a texture with mips is refused, and the message says why. The texels around the region are needed to filter its edges into the smaller levels, and the engine doesn't have them: it keeps no copy of what was uploaded.

The filter runs on the CPU, in the update. That keeps every backend's levels identical, as they are for a texture made whole, and costs a quarter of the image in borrowed scratch memory (an eighth, for a volume). It is not free: a large image redrawn every frame is better without mips.

**Turned down:**

- **Refusing** any update of a texture with mips. Mips per tile are half the reason to have arrays, and a blank array could then never have them.
- **Keeping a copy** of each mipped texture to filter small regions from. It would double the memory of every texture for the few that are updated in part.
- **Making the levels on the GPU.** WebGPU and DirectX 12 have no such command, so it means a pipeline per format and shape on each backend, and results that differ between them.
- **Taking each level from the app.** It is the most flexible and the easiest to get wrong, since a level left out is garbage that shows only at a distance. Nothing above prevents adding it for hand-drawn mips.

Mips of a volume halve all three axes and average eight texels. Volumes are made *without* them unless asked, unlike images. A shader that looks a colour up in a grading table samples at coordinates that jump from pixel to pixel, which reads to the GPU as a table seen from far away: with mips it would pick a small level and grade wrongly.

## The shader must agree

A texture whose shape isn't the one the shader declared is reported by some APIs' validation layers, is undefined without them, and usually draws black. So the engine checks it, always, on every backend, in one place.

Reflection already names each sampled texture's shape. `DefineTechnique` keeps them in slot order, and they are held against:

- **a material's textures**, when the material or the technique is made (whichever is second), on hot reload, and at the first draw of a pair, which is where a material's other mismatches are found;
- **a pass's sampled inputs**, at the draw or dispatch, where a graph's targets are flat or cubes;
- **a draw list's textures**. A draw list is flat only: its vertices have two texture coordinates and nowhere to put a layer.

The error names the technique, the shader's variable and the shape it was declared with, and the texture and the shape it has. A technique that declares a sampler no Kaldra texture can fill (a cube array, a 1D or a multisampled texture) is refused when it is defined.

**Turned down:** checking only in builds with record validation on. The checks that are optional are those another layer would report anyway. This one is silent. It costs a comparison per sampled input, and nothing per material draw after the first.

## Picking a layer

The layer is the third texture coordinate, so there is no new draw verb and no engine notion of a sprite. An instance carries it as a whole number, and `VertexFormat.UInt` is there so that it can:

```csharp
struct Tile { public Vector2 Place; public uint Picture; }
```

```hlsl
struct VsOut { float4 clip : SV_Position; float2 uv; nointerpolation uint picture; };
…
return tiles.Sample(float3(input.uv, input.picture));
```

`nointerpolation` matters. Interpolated across a triangle, a layer that is the same at every corner can still arrive as 6.9999998, and backends don't agree on what a fraction means: some round it to the nearest layer and some cut it off. A whole number that isn't interpolated is the same everywhere.

A layer past the last is not something the engine can see, since the GPU reads it from the instance. Every API clamps it to the last layer.

## Limits

`EngineCapabilities` gains `MaxTextureSize`, `MaxTextureLayers` and `MaxVolumeSize`. A texture past one of them is refused with the limit and the capability's name. What can be relied on everywhere is WebGPU's minimum: 8192 across, 256 layers, and a volume of 2048 a side. Desktop GPUs have 2048 layers.

On WebGPU a device has those minimums unless more is asked for, so the engine asks for what the adapter has. That is the same promise as elsewhere (this machine's real limit), and 256 tiles is few enough that a game would meet the minimum early.

**Turned down:** splitting an array that is too big into several. The shader would have to know, and a technique that works only below a hidden number is worse than an error that states it.

## WebGPU

WebGPU fixes a view's dimension in the pipeline's bind group layout, not when a texture is bound. The binding model already reads it from the emitted WGSL for cube depth targets (`texture_depth_cube`), so arrays and volumes are more entries in that table, and the check above guarantees that a texture bound to a slot has the view its layout was made with.

Uploaded cubes were refused here for want of the same thing. A cube is six layers with a cube view, so they now come with arrays.

## What is left out

- **Arrays and volumes as render targets, or written by compute.** Those need an axis on `ResourceHandle` and `Domain` and, for arrays, barriers per layer: [subresource-state.md](subresource-state.md) and `Planning.md` §5.1 ②. `TextureShape` is meant to be the word that work uses too. [Issue 200](https://github.com/AtomicBlom/Kaldra/issues/200).
- **An uploaded texture beside a graph's targets in one draw.** A draw takes its textures from a material or from the graph, never both, whatever their shape. So a pass over the finished frame can't grade it by an uploaded table; a material can grade its own colour. Volumes make that worth changing, but it is a change to how every draw binds, not to textures.
- **Cube arrays, 1D textures and compressed formats.**
- **Arrays in the UI's draw lists**, as above.
- **Reading a texture's size in a shader.** `GetDimensions` on a combined `Sampler2DArray` compiles to wrong code for WebGPU and Metal in the Slang version in use. Pass the count in a constant instead.
