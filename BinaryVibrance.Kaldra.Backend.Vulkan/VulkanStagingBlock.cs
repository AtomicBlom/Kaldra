using VMASharp;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace BinaryVibrance.Kaldra.Backend.Vulkan;

/// <summary>One of the host-visible buffers that uploads are staged in, mapped for as long as it lives.</summary>
internal readonly record struct VulkanStagingBlock(Buffer Buffer, Allocation Allocation, nint Mapped);
