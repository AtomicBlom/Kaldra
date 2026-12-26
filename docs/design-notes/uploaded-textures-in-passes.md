# Uploaded textures in a pass

How one draw or dispatch samples both what the graph rendered and what the app uploaded: a finished frame and the colour table that grades it, a scene and the blue noise that dithers it, a lit mesh with its own albedo and the shadow map.

A draw had two places to take textures from, and they were exclusive: a `Material`, which holds textures the app uploaded, or `Sampled`, which held graph targets. A `FullScreen` draw and a dispatch had only the second. So the one thing a volume texture is most wanted for, grading a finished frame, was the one place it couldn't go.

## Named in the draw, in one list

```csharp
var table = engine.CreateTexture(TextureData.FromVolume(…));

g.Pass("grade").Samples(lit).Writes(g.Backbuffer)
	.Draw(ctx => ctx.FullScreen("grade", lit, table));
```

`FullScreen`'s inputs, a dispatch's `sampled` and `DrawCall.Sampled` take graph targets and uploaded textures together, in any order. A `Texture` is a stable handle, so the closure may capture it, or read a member of something stable that it captures and so change the texture from frame to frame.

The pass declares the target with `.Samples`, as before, and says nothing about the table. A declaration is there for something to be derived from it: an order, a barrier, a lifetime. An uploaded texture is written between frames and only read inside one, so there is nothing to derive.

Each entry is a `TextureRef`, the type a draw list already used for "an uploaded texture or a graph's". A handle of either kind converts to it, so nobody writes the name.

**Turned down:**

- **Declaring it on the pass** (`.Samples(table)`). It would look like the declaration beside it and mean something else, since nothing follows from it. It would also freeze the texture into the graph, so swapping one table for another would be a graph rebuild where it should be an assignment.
- **A material that a full-screen draw may take too.** A material is a fixed bundle that keeps its textures for the engine's life, so a table could never be replaced and released. It would also need a slot rule in two halves, with the material's textures in some of the shader's samplers and the graph's in the rest, and the author would have to know which half a sampler was in.
- **A second list** for uploaded textures, bound after the graph's targets. It is simple to implement, and the shader's author pays: two samplers couldn't be swapped, or one added in the middle, without knowing where each one's texture came from.

## The k-th texture goes to the k-th sampler

That is the whole rule, and it is the one graph targets already had: a shader's samplers are filled in the order it declares them. Whether a texture was rendered or uploaded doesn't matter, and neither does its shape.

```hlsl
Sampler2D frame;   // the first texture the draw names
Sampler3D table;   // the second
```

The rule is only as good as what happens when the two disagree, so the engine checks it at every draw and dispatch, on every backend, with record validation off as well as on:

| Mistake | What is thrown |
|---|---|
| A sampler with no texture for it | `TechniqueMismatchException`, naming the sampler |
| More textures than samplers | `TechniqueMismatchException` |
| A `TextureRef` or `Texture` that was never assigned | `InvalidDrawCallException`, naming the sampler |
| A released texture | `InvalidDrawCallException`, naming the sampler |
| An uploaded texture of the wrong shape | `TechniqueMismatchException`, naming the sampler and both shapes |
| An uploaded texture for a sampler read by comparison (`Sampler2DShadow`) | `TechniqueMismatchException`; an uploaded texture is a colour format, and only depth can be compared |
| A graph target of the wrong shape | `PassBindingException`, as before |

They are always on because each is silent otherwise. A sampler left without a texture was an unwritten descriptor on Vulkan, whatever the last draw left there on DirectX 12 and nothing at all on Metal. One comparison of two counts, and one or two per texture, is what it costs. Only the check that a graph target was *declared* is still one that record validation turns off, because the wrong layout it leads to is something the API's own validation reports.

A shader that declares a sampler it never reads must still be given a texture for it, as a material always had to. Reflection doesn't say which are read.

**Turned down:** matching by name (`("table", table)`). It would survive a reordered shader, but every draw would carry strings to look up, and one name out of date is no better than one place out of order. The error names the sampler, which is what a name would have been for.

## Lifetime

A texture named by a draw isn't pinned. It may be released between frames like any other, and then:

- its handle is dead at once, so **the next draw that names it throws**, saying which pass, technique and sampler;
- the image itself is destroyed only when no frame in flight can read it, as for every released texture;
- the descriptor sets and bind groups that name it are dropped when it is released, before its handle can be reused by another.

That makes replacing a table two lines in any order that ends with the draw naming the new one: create, assign, release the old.

To know that a texture is dead, the engine keeps the ids of the live ones in the neutral layer, where the other checks are. Each backend's store refuses a dead id too, but only with a number, and a number doesn't say which of forty draws to look at.

**Turned down:** refusing to release a texture that a graph draws with, as a material's is refused. A material is a thing the engine holds, so it knows. A closure is code: the engine learns what it names only when it runs, and what it named last frame says nothing about the next.

## Materials

A draw takes its textures from its `Material` *or* from `Sampled`, and one with both is refused (`InvalidDrawCallException`). `Sampled` used to be ignored when there was a material, without a word.

A mesh that needs its own textures and a graph's names them all in `Sampled`:

```csharp
ctx.Draw(new DrawCall { Mesh = m, Technique = "forward", Sampled = [albedo, normals, shadowMap] });
```

What it gives up is what else a material carries, its parameter block, which goes in `Uniforms` instead. Letting the two add up is [left out](#what-is-left-out).

## Callers with a list of handles already

A caller may have built a `ResourceHandle[]` once, to draw with every frame, or may pass on a `params ReadOnlySpan<ResourceHandle>` of its own. Those still compile, and so does a handle whose type is only known as `ResourceHandle`. The parameter type is `SampledTextures`, a `ref struct` over either a span of `TextureRef` or a span of `ResourceHandle`, which converts from both and from arrays of both, and which a `params` list or a collection expression builds on the stack. It holds the caller's memory and copies nothing, so a draw still allocates nothing.

**Turned down:** a plain `ReadOnlySpan<TextureRef>`. It is one type fewer, and every such caller would have to be changed, in each app, for a feature it may not use.

A `TextureRef` converts from any graph handle, so a buffer named as a texture compiles, as it always did for a full-screen draw. It is refused by name when it is recorded.

## In the backends

Each backend already had one function that turns a texture id into a view for a draw list, where both kinds were always allowed. The draw, the full-screen draw and the dispatch now use the same one. Two differences between backends came to light, both of which only an uploaded texture shows:

- **The address mode.** Vulkan gave sampled inputs a clamping sampler whatever the technique's `Address`, where the other three gave them the technique's. A graph's target is rarely sampled outside 0 to 1, so nobody saw it, but noise tiled over a frame is sampled nowhere else. Vulkan now does as the others do.
- **Compute.** DirectX 12 left an uploaded texture in the state a pixel shader reads, which is not the state a compute shader reads. It is now in both.

There is one sampler for all of a technique's textures (plus one that compares), so a frame and a noise texture share a filter and an address mode. Where they need different ones the shader can make up for it: `(floor(p) + 0.5) / size` is the middle of a texel, which reads as that texel alone whatever the filter, and `frac` repeats a texture under a clamping sampler. (`Load` would need no sampler at all, but on a combined one the Slang version in use compiles it to wrong code for every target but SPIR-V.)

## What is left out

- **A material and `Sampled` in one draw.** The slots are easy to state (`Sampled` fills the shader's last samplers and the material those before), and it would let a mesh keep its material when a pass adds a shadow map. But a material is checked when it is made, against how many textures the technique samples, and that count would no longer be the material's to meet: too few would be found only at the draw. That trade wants a real renderer to decide it.
- **A sampler per texture**, for the reason above. It is a change to how a technique is described.
- **Uploaded textures in `DispatchSkin`**, which samples nothing.
