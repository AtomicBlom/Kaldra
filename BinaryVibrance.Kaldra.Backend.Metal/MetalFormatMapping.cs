using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>The neutral formats and fixed-function states, as Metal names them.</summary>
internal static class MetalFormatMapping
{
	/// <summary>
	/// The format a frame draws into and presents: half floats for HDR output, which keep the linear values above 1 that
	/// extended-range sRGB shows as highlights, sRGB bytes otherwise, which encode the linear output as it is written.
	/// </summary>
	public static Mtl.PixelFormat Backbuffer(bool hdr) => hdr ? Mtl.PixelFormat.Rgba16Float : Mtl.PixelFormat.Bgra8UnormSrgb;

	/// <summary>How a capture reads a backbuffer of <paramref name="format"/>, one of those <see cref="Backbuffer"/> names.</summary>
	public static CaptureLayout CaptureLayoutOf(Mtl.PixelFormat format) => format switch
	{
		Mtl.PixelFormat.Bgra8Unorm or Mtl.PixelFormat.Bgra8UnormSrgb => CaptureLayout.Bgra8,
		Mtl.PixelFormat.Rgba16Float => CaptureLayout.Rgba16Float,
		_ => throw new MetalException($"No capture layout for a {format} backbuffer."),
	};

	public static Mtl.PixelFormat ToMetal(Format format) => format switch
	{
		Format.Rgba8Srgb => Mtl.PixelFormat.Rgba8UnormSrgb,
		Format.Rgba8Unorm => Mtl.PixelFormat.Rgba8Unorm,
		Format.Bgra8Srgb => Mtl.PixelFormat.Bgra8UnormSrgb,
		Format.Rgb10A2 => Mtl.PixelFormat.Rgb10A2Unorm,
		Format.Rgba16F => Mtl.PixelFormat.Rgba16Float,
		Format.R16F => Mtl.PixelFormat.R16Float,
		Format.R32F => Mtl.PixelFormat.R32Float,
		Format.R32Uint => Mtl.PixelFormat.R32Uint,
		Format.Rg16F => Mtl.PixelFormat.Rg16Float,
		Format.Depth32F => Mtl.PixelFormat.Depth32Float,
		Format.Rg32F => Mtl.PixelFormat.Rg32Float,
		Format.Rgba32F => Mtl.PixelFormat.Rgba32Float,
		_ => throw new MetalException($"No Metal pixel format for {format}."),
	};

	public static Mtl.VertexFormat ToMetal(VertexFormat format) => format switch
	{
		VertexFormat.Float => Mtl.VertexFormat.Float,
		VertexFormat.Float2 => Mtl.VertexFormat.Float2,
		VertexFormat.Float3 => Mtl.VertexFormat.Float3,
		VertexFormat.Float4 => Mtl.VertexFormat.Float4,
		VertexFormat.UInt4 => Mtl.VertexFormat.UInt4,
		VertexFormat.Half4 => Mtl.VertexFormat.Half4,
		VertexFormat.UNorm4 => Mtl.VertexFormat.UChar4Normalized,
		_ => throw new MetalException($"No Metal vertex format for {format}."),
	};

	public static Mtl.PixelFormat ToMetal(TextureFormat format) => format switch
	{
		TextureFormat.Rgba8Srgb => Mtl.PixelFormat.Rgba8UnormSrgb,
		TextureFormat.Rgba8Unorm => Mtl.PixelFormat.Rgba8Unorm,
		TextureFormat.Rgba16F => Mtl.PixelFormat.Rgba16Float,
		_ => throw new MetalException($"No Metal pixel format for texture format {format}."),
	};

	/// <summary>Bytes per texel of a source-image encoding, which sizes each mip's rows.</summary>
	public static int BytesPerTexel(TextureFormat format) => format switch
	{
		TextureFormat.Rgba8Srgb or TextureFormat.Rgba8Unorm => 4,
		TextureFormat.Rgba16F => 8,
		_ => throw new MetalException($"No texel size for texture format {format}."),
	};

	/// <summary>Bytes per texel of a graph format, for copying one out to the CPU.</summary>
	public static int BytesPerTexel(Format format) => format switch
	{
		Format.Rgba8Srgb or Format.Rgba8Unorm or Format.Bgra8Srgb or Format.Rgb10A2 or Format.R32F or Format.R32Uint or Format.Rg16F or Format.Depth32F => 4,
		Format.R16F => 2,
		Format.Rgba16F or Format.Rg32F => 8,
		Format.Rgba32F => 16,
		_ => throw new MetalException($"No texel size for {format}."),
	};

	public static bool IsDepth(Mtl.PixelFormat format) => format == Mtl.PixelFormat.Depth32Float;

	public static Mtl.CompareFunction ToMetal(DepthCompare compare) => compare switch
	{
		DepthCompare.Never => Mtl.CompareFunction.Never,
		DepthCompare.Less => Mtl.CompareFunction.Less,
		DepthCompare.Equal => Mtl.CompareFunction.Equal,
		DepthCompare.LessOrEqual => Mtl.CompareFunction.LessEqual,
		DepthCompare.Greater => Mtl.CompareFunction.Greater,
		DepthCompare.NotEqual => Mtl.CompareFunction.NotEqual,
		DepthCompare.GreaterOrEqual => Mtl.CompareFunction.GreaterEqual,
		DepthCompare.Always => Mtl.CompareFunction.Always,
		_ => throw new MetalException($"No Metal compare function for {compare}."),
	};

	public static Mtl.SamplerAddressMode ToMetal(SamplerAddress address) => address switch
	{
		SamplerAddress.Clamp => Mtl.SamplerAddressMode.ClampToEdge,
		SamplerAddress.Repeat => Mtl.SamplerAddressMode.Repeat,
		SamplerAddress.MirrorRepeat => Mtl.SamplerAddressMode.MirrorRepeat,
		SamplerAddress.ClampToBorder => Mtl.SamplerAddressMode.ClampToZero,
		SamplerAddress.MirrorClampToEdge => Mtl.SamplerAddressMode.MirrorClampToEdge,
		_ => throw new MetalException($"No Metal address mode for {address}."),
	};

	public static Mtl.CullMode ToMetal(CullMode cull) => cull switch
	{
		CullMode.None => Mtl.CullMode.None,
		CullMode.Back => Mtl.CullMode.Back,
		CullMode.Front => Mtl.CullMode.Front,
		_ => throw new MetalException($"No Metal cull mode for {cull}."),
	};

	/// <summary>The blend factors of a mode, the same for colour and alpha, as the other backends have them.</summary>
	public static (bool Enabled, Mtl.BlendFactor Source, Mtl.BlendFactor Destination) ToMetal(BlendMode blend) => blend switch
	{
		BlendMode.None => (false, Mtl.BlendFactor.One, Mtl.BlendFactor.Zero),
		BlendMode.AlphaOver => (true, Mtl.BlendFactor.SourceAlpha, Mtl.BlendFactor.OneMinusSourceAlpha),
		BlendMode.PremultipliedAlpha => (true, Mtl.BlendFactor.One, Mtl.BlendFactor.OneMinusSourceAlpha),
		BlendMode.Additive => (true, Mtl.BlendFactor.One, Mtl.BlendFactor.One),
		BlendMode.Multiply => (true, Mtl.BlendFactor.DestinationColor, Mtl.BlendFactor.Zero),
		_ => throw new MetalException($"No Metal blend factors for {blend}."),
	};
}
