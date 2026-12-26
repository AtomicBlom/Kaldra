# BinaryVibrance.Kaldra.Assets — neutral asset I/O

`BinaryVibrance.Kaldra.Assets` provides image decoding, glTF model loading, and CPU mip-chain generation for the [Kaldra render-graph engine](https://github.com/AtomicBlom/Kaldra), with no reference to any graphics API.

## What's included

| Feature | Detail |
|---|---|
| Image decoding | `StbImageSharp` — PNG, JPEG, BMP, TGA, HDR → `TextureData` |
| CPU mip generation | Deterministic box-filter mip chain; byte-identical output on Vulkan and DirectX 12 |
| glTF loading | `SharpGLTF` → neutral `MeshData` / `Vertex` (pos + normal + uv + tangent) |
| `Vertex` | The canonical engine vertex type; carries tangent for normal mapping |

## Usage

```csharp
// Load a texture (all mips built on CPU)
TextureData tex = ImageLoader.Load("albedo.png", TextureFormat.Rgba8Srgb);

// Images of one size as an array texture, a file to a layer
TextureData tiles = ImageLoader.LoadLayers(["grass.png", "sand.png", "water.png"], TextureFormat.Rgba8Srgb);

// Load a glTF scene
GltfModel model = GltfLoader.Load("character.glb");
```

The engine backends (`BinaryVibrance.Kaldra.Backend.Vulkan`, `BinaryVibrance.Kaldra.Backend.DirectX12`) accept `TextureData` and `MeshData` directly and upload them to the GPU.

## No GPU dependency

`BinaryVibrance.Kaldra.Assets` contains only managed code and runs headless — useful in content pipelines, asset processors, and server-side build tools that need to inspect or transform assets without a GPU.
