using System.Runtime.InteropServices;

namespace BinaryVibrance.Kaldra.Backend.Metal.Interop;

/// <summary>
/// Metal's C enums and structs, with the values its headers give them. An <c>NSUInteger</c> enum is 64 bits on every
/// platform Metal runs on, so each is a <see cref="ulong"/> here and crosses as <see cref="nuint"/>.
/// </summary>
internal static class Mtl
{
	public enum PixelFormat : ulong
	{
		Invalid = 0,
		R16Float = 25,
		R32Uint = 53,
		R32Float = 55,
		Rg16Float = 65,
		Rgba8Unorm = 70,
		Rgba8UnormSrgb = 71,
		Bgra8Unorm = 80,
		Bgra8UnormSrgb = 81,
		Rgb10A2Unorm = 90,
		Rg32Float = 105,
		Rgba16Float = 115,
		Rgba32Float = 125,
		Depth32Float = 252,
	}

	public enum LoadAction : ulong
	{
		DontCare = 0,
		Load = 1,
		Clear = 2,
	}

	public enum StoreAction : ulong
	{
		DontCare = 0,
		Store = 1,
		MultisampleResolve = 2,
		StoreAndMultisampleResolve = 3,
		Unknown = 4,
	}

	/// <summary>MTLStorageMode, as a texture descriptor takes it.</summary>
	public enum StorageMode : ulong
	{
		Shared = 0,
		Managed = 1,
		Private = 2,
		Memoryless = 3,
	}

	/// <summary>MTLResourceOptions, as a buffer is made with: the storage mode sits at bit 4.</summary>
	[Flags]
	public enum ResourceOptions : ulong
	{
		StorageModeShared = 0,
		CpuCacheModeWriteCombined = 1,
		StorageModePrivate = 2 << 4,
	}

	[Flags]
	public enum TextureUsage : ulong
	{
		Unknown = 0,
		ShaderRead = 1,
		ShaderWrite = 2,
		RenderTarget = 4,
	}

	public enum TextureType : ulong
	{
		Type2D = 2,
		Type2DArray = 3,
		Type2DMultisample = 4,
		TypeCube = 5,
		Type3D = 7,
	}

	public enum PrimitiveType : ulong
	{
		Triangle = 3,
	}

	public enum IndexType : ulong
	{
		UInt16 = 0,
		UInt32 = 1,
	}

	public enum CullMode : ulong
	{
		None = 0,
		Front = 1,
		Back = 2,
	}

	public enum Winding : ulong
	{
		Clockwise = 0,
		CounterClockwise = 1,
	}

	public enum BlendFactor : ulong
	{
		Zero = 0,
		One = 1,
		SourceColor = 2,
		OneMinusSourceColor = 3,
		SourceAlpha = 4,
		OneMinusSourceAlpha = 5,
		DestinationColor = 6,
		OneMinusDestinationColor = 7,
		DestinationAlpha = 8,
		OneMinusDestinationAlpha = 9,
	}

	public enum BlendOperation : ulong
	{
		Add = 0,
	}

	public enum CompareFunction : ulong
	{
		Never = 0,
		Less = 1,
		Equal = 2,
		LessEqual = 3,
		Greater = 4,
		NotEqual = 5,
		GreaterEqual = 6,
		Always = 7,
	}

	public enum SamplerMinMagFilter : ulong
	{
		Nearest = 0,
		Linear = 1,
	}

	public enum SamplerMipFilter : ulong
	{
		NotMipmapped = 0,
		Nearest = 1,
		Linear = 2,
	}

	public enum SamplerAddressMode : ulong
	{
		ClampToEdge = 0,
		MirrorClampToEdge = 1,
		Repeat = 2,
		MirrorRepeat = 3,
		ClampToZero = 4,
		ClampToBorderColor = 5,
	}

	// MTLGPUFamily, an NSInteger enum: the families the backend asks a device about.
	public enum GpuFamily : long
	{
		Apple3 = 1003,
		Apple7 = 1007,
		Mac2 = 2002,
	}

	public enum CommandBufferStatus : ulong
	{
		NotEnqueued = 0,
		Enqueued = 1,
		Committed = 2,
		Scheduled = 3,
		Completed = 4,
		Error = 5,
	}

	public enum VertexFormat : ulong
	{
		Invalid = 0,
		UChar4Normalized = 9,
		Half4 = 27,
		Float = 28,
		Float2 = 29,
		Float3 = 30,
		Float4 = 31,
		UInt = 36,
		UInt4 = 39,
	}

	public enum VertexStepFunction : ulong
	{
		Constant = 0,
		PerVertex = 1,
		PerInstance = 2,
	}

	/// <summary>MTLCounterSamplingPoint: where a device can sample its counters.</summary>
	public enum CounterSamplingPoint : ulong
	{
		AtStageBoundary = 0,
		AtDrawBoundary = 1,
		AtDispatchBoundary = 2,
		AtTileDispatchBoundary = 3,
		AtBlitBoundary = 4,
	}

	/// <summary>MTLCounterDontSample: the sample index that takes no sample.</summary>
	public static readonly nuint CounterDontSample = nuint.MaxValue;

	/// <summary>MTLCounterErrorValue: what a resolved sample holds when the GPU could not take it.</summary>
	public const ulong CounterErrorValue = ulong.MaxValue;

	[StructLayout(LayoutKind.Sequential)]
	public struct ClearColor(double red, double green, double blue, double alpha)
	{
		public double Red = red;
		public double Green = green;
		public double Blue = blue;
		public double Alpha = alpha;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct Viewport(double originX, double originY, double width, double height, double zNear, double zFar)
	{
		public double OriginX = originX;
		public double OriginY = originY;
		public double Width = width;
		public double Height = height;
		public double ZNear = zNear;
		public double ZFar = zFar;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct ScissorRect(nuint x, nuint y, nuint width, nuint height)
	{
		public nuint X = x;
		public nuint Y = y;
		public nuint Width = width;
		public nuint Height = height;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct Size(nuint width, nuint height, nuint depth)
	{
		public nuint Width = width;
		public nuint Height = height;
		public nuint Depth = depth;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct Region(nuint x, nuint y, nuint z, nuint width, nuint height, nuint depth)
	{
		public nuint X = x;
		public nuint Y = y;
		public nuint Z = z;
		public nuint Width = width;
		public nuint Height = height;
		public nuint Depth = depth;
	}

	/// <summary>Foundation's NSRange: a run of <see cref="Length"/> items from <see cref="Location"/>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct NSRange(nuint location, nuint length)
	{
		public nuint Location = location;
		public nuint Length = length;
	}

	/// <summary>CGSize: a CAMetalLayer's drawable size, in pixels.</summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct CGSize(double width, double height)
	{
		public double Width = width;
		public double Height = height;
	}
}
