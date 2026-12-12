using BinaryVibrance.Kaldra.Core.Graph;
using VkFormat = Silk.NET.Vulkan.Format;

namespace BinaryVibrance.Kaldra.Backend.Vulkan;

/// <summary>
/// Translates the backend-neutral <see cref="Format"/> vocabulary into concrete
/// Vulkan formats. This is the only place the abstract formats become Vulkan-specific — keeping it out
/// of Core/Graph is what lets a DirectX12 backend supply its own mapping later.
/// </summary>
internal static class VulkanFormatMapping
{
	/// <summary>Map an abstract resource format to its Vulkan format.</summary>
	public static VkFormat ToVulkan(Format format) => format switch
	{
		Format.Rgba8Srgb => VkFormat.R8G8B8A8Srgb,
		Format.Rgba8Unorm => VkFormat.R8G8B8A8Unorm,
		Format.Bgra8Srgb => VkFormat.B8G8R8A8Srgb,
		Format.Rgb10A2 => VkFormat.A2B10G10R10UnormPack32,
		Format.Rgba16F => VkFormat.R16G16B16A16Sfloat,
		Format.R16F => VkFormat.R16Sfloat,
		Format.R32F => VkFormat.R32Sfloat,
		Format.R32Uint => VkFormat.R32Uint,
		Format.Rg16F => VkFormat.R16G16Sfloat,
		Format.Depth32F => VkFormat.D32Sfloat,
		Format.Rg32F => VkFormat.R32G32Sfloat,
		Format.Rgba32F => VkFormat.R32G32B32A32Sfloat,
		_ => throw new VulkanException($"No Vulkan format mapping for {format}."),
	};
}
