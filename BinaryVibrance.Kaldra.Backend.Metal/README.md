# BinaryVibrance.Kaldra.Backend.Metal — Metal backend

`BinaryVibrance.Kaldra.Backend.Metal` is the Metal backend for the [Kaldra render-graph engine](https://github.com/AtomicBlom/Kaldra). It records the engine's backend-neutral `GraphSchedule` into Metal command buffers and presents into a `CAMetalLayer`, or, with no window, draws into textures of its own.

## Requirements

- An Apple device with Metal: an iPhone or iPad through `BinaryVibrance.Kaldra.Hosting.iOS`. The backend also registers on macOS, which has no Kaldra host yet; the engine's tests draw offscreen there.
- .NET 11. The backend is a plain `net11.0` library: it calls Metal through the Objective-C runtime (`objc_msgSend` through function pointers), so it builds on any machine and needs no Apple target framework or bindings.
- `SamplerAddress.MirrorClampToEdge` needs an Apple7-family GPU (A14, M1) or any Mac GPU. On an older GPU a technique that asks for it is refused at `DefineTechnique`.

## What's included

- `MetalBackend`: the `IRenderBackend` registration. It registers itself through a `[ModuleInitializer]` only where the system hands out a Metal device, so referencing the assembly elsewhere costs nothing.
- `MetalSurface`: what a host passes to `Create`, the `CAMetalLayer`'s handle. The host sizes the engine in the layer's pixels.
- `Surface.Offscreen` in its place: the engine draws into a texture per frame slot and presents nothing.
- HDR output (`EngineSettings.HdrOutput`): the layer presents half floats (`RGBA16Float`) in extended linear sRGB (`kCGColorSpaceExtendedLinearSRGB`) with `wantsExtendedDynamicRangeContent` on, Metal's counterpart of the scRGB the Vulkan and DirectX 12 backends present: linear, sRGB's primaries, values above 1 kept. It takes iOS 16 or macOS; on iOS 15 the layer is drawn in SDR, a warning says so, and `IRenderContext.HdrOutput` is false. Offscreen, HDR output is half floats with nothing more to ask. Captures of an HDR frame are half floats too, written to an `.exr`.
  - Where scRGB fixes 1.0 at 80 nits, extended linear sRGB puts 1.0 at the display's SDR white, which follows its brightness setting, and shows values above it as far as the display's headroom goes. A tone map that scales its output for scRGB's 80 nits draws brighter here.
  - Whether the screen can show anything above SDR white is the host's to ask, as it is on every backend: the iOS host turns HDR output off on a screen with no headroom.
- `MetalEngineSettings.ShaderDirectory` and `ShaderResolver`: how the engine finds an app's shaders (`<name>.metal` and its `<name>.metal.json` reflection sidecar), loose under `ShaderDirectory` (a `shaders` folder beside the app by default), or else through `ShaderResolver`, which the iOS host sets to read the ones the SDK embeds. `WatchShaderDirectory` reloads the loose ones when they change. The engine's own shaders are embedded in the backend.
- Frame capture (`IEngine.RequestCapture`): the frame's backbuffer is copied out at its end, and the file is written, or the app given the pixels, once that frame has completed.
- GPU timing (`GpuTimingEnabled`, `LastFrameTimings`, `LastFrameGpuMilliseconds`) on an Apple GPU: an iPhone, an iPad or an Apple silicon Mac. Each encoder a pass opens samples the GPU's timestamp counter set at the boundaries of its stages, as its pass descriptor's `sampleBufferAttachments` name them: a render pass as its vertex stage starts and its fragment stage ends, a compute pass as its encoder starts and ends. A pass opened in several encoders (a draw list's opacity layer closes it and opens it again) runs from its first encoder's start to its last one's end. The samples are resolved once the engine has waited for the frame, two frames after it was recorded, as on the other backends. GPU ticks are turned into milliseconds by the ratio of how far the CPU's clock and the GPU's moved between two readings of both (`sampleTimestamps:gpuTimestamp:`). A pass the GPU took no sample for reads as the gap it sits in, at most. On a GPU that can't sample a timestamp at a pass's stage boundaries, or has no timestamp counter set, `EngineCapabilities.GpuTiming` is false, `GpuTimingEnabled` stays false, and the engine logs why when it starts.
- Shaders are Slang compiled to Metal Shading Language source at build time (`KaldraEmitMetal`), and the device compiles that source when a technique is defined, so building needs no Mac.
- Two frames in flight. Metal tracks hazards between encoders itself, so the graph's barriers aren't emitted: only each attachment's derived load and store actions reach the render pass, and a multisampled target resolves through its store action.
- No per-frame allocation in steady state. CPU-written buffers are per frame slot, and per-frame uploads come from a ring.
- `UpdateTexture` waits for no frame in flight. Until a frame that could sample a texture has been submitted, an update writes into it directly, so filling in a sheet while loading keeps no copies. After that its texels are staged in 4 MB blocks and blitted by a command buffer of its own, committed ahead of the frame that follows; when the blocks are full it is committed part-way and waited for, so what waits is bounded however much is written.

## Usage

```csharp
// In your host, with the view's CAMetalLayer:
var settings = new MetalEngineSettings { ShaderResolver = name => LoadShader(name) };
IEngine engine = new MetalBackend().Create(new MetalSurface(layer.Handle), widthInPixels, heightInPixels, settings);
engine.DefineTechnique("lit", new TechniqueDescriptor("lit"));
engine.SetGraph(graph);
// each frame:
engine.Render(inputs);
```

An app built for `net11.0-ios` against [`BinaryVibrance.Kaldra.Sdk`](https://www.nuget.org/packages/BinaryVibrance.Kaldra.Sdk) runs on this backend alone: the SDK picks it from the target framework, compiles and embeds the app's shaders as Metal source, and hosts the app with `BinaryVibrance.Kaldra.Hosting.iOS`.
