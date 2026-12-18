using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>Samplers by what they do, made once each: a technique's filter and address mode, or a comparison.</summary>
internal sealed class MetalSamplerCache(MtlDevice device) : IDisposable
{
	private readonly Dictionary<(bool Linear, SamplerAddress Address), nint> _samplers = [];
	private readonly Dictionary<DepthCompare, nint> _comparisons = [];

	public nint Get(bool linear, SamplerAddress address)
	{
		if (_samplers.TryGetValue((linear, address), out var sampler))
			return sampler;
		var descriptor = MtlSamplerDescriptor.Create(linear, MetalFormatMapping.ToMetal(address));
		sampler = device.NewSamplerState(descriptor);
		descriptor.Release();
		_samplers[(linear, address)] = sampler;
		return sampler;
	}

	/// <summary>A linear, clamped sampler that compares by <paramref name="compare"/>, for a shadow map.</summary>
	public nint GetComparison(DepthCompare compare)
	{
		if (_comparisons.TryGetValue(compare, out var sampler))
			return sampler;
		var descriptor = MtlSamplerDescriptor.Create(linear: true, Mtl.SamplerAddressMode.ClampToEdge);
		descriptor.SetCompare(MetalFormatMapping.ToMetal(compare));
		sampler = device.NewSamplerState(descriptor);
		descriptor.Release();
		_comparisons[compare] = sampler;
		return sampler;
	}

	public void Dispose()
	{
		foreach (var sampler in _samplers.Values)
			ObjC.Release(sampler);
		foreach (var sampler in _comparisons.Values)
			ObjC.Release(sampler);
		_samplers.Clear();
		_comparisons.Clear();
	}
}
