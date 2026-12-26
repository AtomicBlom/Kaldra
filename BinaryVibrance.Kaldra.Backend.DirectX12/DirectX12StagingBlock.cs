using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace BinaryVibrance.Kaldra.Backend.DirectX12;

/// <summary>One of the <c>UPLOAD</c>-heap buffers that uploads are staged in, mapped for as long as it lives.</summary>
internal readonly record struct DirectX12StagingBlock(ComPtr<ID3D12Resource> Buffer, nint Mapped);
