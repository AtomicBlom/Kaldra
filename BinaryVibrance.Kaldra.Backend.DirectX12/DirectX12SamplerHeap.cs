using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Materials;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace BinaryVibrance.Kaldra.Backend.DirectX12;

/// <summary>
/// The shader-visible heap of every sampler a technique can ask for, each at a place of its own, written once when the
/// engine starts. A root signature's sampler table always starts at <see cref="Table"/> and its ranges name their samplers
/// by place (<see cref="PlaceOf(bool, SamplerAddress)"/>), so every technique binds the same table.
/// <para>
/// <b>Why not static samplers.</b> NVIDIA's driver keeps a static sampler in a compiled pipeline as its place among the
/// static samplers the process has made. A pipeline loaded from the persistent cache then reads through whichever sampler
/// has that place in this run: another technique's when they bake in another order, or none. Nothing reports it, and it is
/// not only techniques of one shader that it mixes up. A pipeline whose samplers come from a heap holds nothing of them.
/// </para>
/// </summary>
internal sealed unsafe class DirectX12SamplerHeap : IDisposable
{
	// NVIDIA's driver reads zero through the sampler whose GPU handle ends so, in every block of handles
	private const ulong HandleBlock = 0x20000;
	private const ulong UnreadableHandle = 0x1FFE0;

	private static readonly uint Addressed = 2 * (uint)Enum.GetValues<SamplerAddress>().Length;
	private static readonly uint Count = Addressed + (uint)Enum.GetValues<DepthCompare>().Length;

	private ComPtr<ID3D12DescriptorHeap> _heap;

	public DirectX12SamplerHeap(DirectX12Context ctx)
	{
		var step = ctx.Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.Sampler);
		// Room for the samplers twice: a heap this small meets the unreadable handle in one half at most
		var desc = new DescriptorHeapDesc { Type = DescriptorHeapType.Sampler, NumDescriptors = 2 * Count, Flags = DescriptorHeapFlags.ShaderVisible };
		SilkMarshal.ThrowHResult(ctx.Device.CreateDescriptorHeap(&desc, out ComPtr<ID3D12DescriptorHeap> heap));
		_heap = heap;

		var gpu = heap.GetGPUDescriptorHandleForHeapStart().Ptr;
		var first = HasUnreadable(gpu, Count * step) ? Count : 0;
		Table = new GpuDescriptorHandle { Ptr = gpu + (first * step) };

		var cpu = heap.GetCPUDescriptorHandleForHeapStart().Ptr + (first * step);
		foreach (var address in Enum.GetValues<SamplerAddress>())
		{
			foreach (var linear in (ReadOnlySpan<bool>)[false, true])
				Write(PlaceOf(linear, address), linear ? Filter.MinMagMipLinear : Filter.MinMagMipPoint, ToTextureAddress(address), ComparisonFunc.Never);
		}
		foreach (var compare in Enum.GetValues<DepthCompare>())
			Write(PlaceOf(compare), Filter.ComparisonMinMagLinearMipPoint, TextureAddressMode.Clamp, DirectX12Technique.ToD3DCompare(compare));

		void Write(uint place, Filter filter, TextureAddressMode address, ComparisonFunc compare)
		{
			var sampler = new SamplerDesc
			{
				Filter = filter,
				AddressU = address,
				AddressV = address,
				AddressW = address,
				ComparisonFunc = compare,
				MinLOD = 0f,
				MaxLOD = float.MaxValue,
			};
			sampler.BorderColor[3] = 1f; // opaque black
			ctx.Device.CreateSampler(&sampler, new CpuDescriptorHandle { Ptr = cpu + (place * step) });
		}
	}

	public ComPtr<ID3D12DescriptorHeap> Heap => _heap;

	/// <summary>Where every technique's sampler table starts.</summary>
	public GpuDescriptorHandle Table { get; }

	/// <summary>The place in <see cref="Table"/> of the sampler a technique's filter and addressing mode ask for.</summary>
	public static uint PlaceOf(bool linear, SamplerAddress address) => (2 * (uint)address) + (linear ? 1u : 0u);

	/// <summary>The place in <see cref="Table"/> of the sampler that compares by <paramref name="compare"/>: filtered, the hardware's 2×2 PCF, and clamped to the edge.</summary>
	public static uint PlaceOf(DepthCompare compare) => Addressed + (uint)compare;

	/// <summary>Whether a sampler in the <paramref name="bytes"/> of descriptors from <paramref name="start"/> has the handle the driver can't read.</summary>
	internal static bool HasUnreadable(ulong start, ulong bytes) => ((UnreadableHandle - start) & (HandleBlock - 1)) < bytes;

	// Exhaustive so a new SamplerAddress member fails loud here instead of silently mapping to Clamp.
	private static TextureAddressMode ToTextureAddress(SamplerAddress address) => address switch
	{
		SamplerAddress.Clamp => TextureAddressMode.Clamp,
		SamplerAddress.Repeat => TextureAddressMode.Wrap,
		SamplerAddress.MirrorRepeat => TextureAddressMode.Mirror,
		SamplerAddress.ClampToBorder => TextureAddressMode.Border,
		SamplerAddress.MirrorClampToEdge => TextureAddressMode.MirrorOnce,
		_ => throw new NotSupportedException($"DirectX12: SamplerAddress '{address}' is not mapped to a TextureAddressMode."),
	};

	public void Dispose() => _heap.Dispose();
}
