using System.Numerics;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Hosting;
using Silk.NET.Vulkan;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// That the validation layer reports a missing barrier when it is given one. The GPU tests take its silence for a pass,
/// and it is just as silent with its synchronisation checks off (<see cref="VulkanSynchronizationChecks"/>). SKIPPED when
/// Vulkan or its validation layer is not usable on this box.
/// </summary>
[NotInParallel] // KaldraLog.Sink is process-wide, and so is bringing a device up
public class VulkanSynchronizationChecksTests
{
	[Test]
	public void The_layer_reports_a_missing_barrier()
	{
		_ = new VulkanEngineSettings(); // load the backend so it self-registers (behind its own IsSupported probe)
		if (!Backends.Available.Any(b => b.Name == "Vulkan"))
			throw new TUnit.Core.Exceptions.SkipTestException("Vulkan is not available on this box.");

		var messages = new List<string>();
		var previous = KaldraLog.Sink;
		KaldraLog.Sink = (_, message) =>
		{
			lock (messages) messages.Add(message);
		};
		try
		{
			FillTwiceWithNothingBetween();
		}
		finally
		{
			KaldraLog.Sink = previous;
		}

		if (messages.Any(m => m.Contains("VK_LAYER_KHRONOS_validation is unavailable")))
			throw new TUnit.Core.Exceptions.SkipTestException("The Vulkan validation layer is not installed on this box.");
		messages.Any(m => m.Contains("WRITE_AFTER_WRITE")).ShouldBeTrue(
			"Two writes to one buffer with no barrier between them went unreported, so Vulkan's synchronisation checks are off. The layer said:\n  "
			+ string.Join("\n  ", messages));
	}

	// Recorded and never submitted: the layer compares the commands of one command buffer as they are recorded.
	private static unsafe void FillTwiceWithNothingBetween()
	{
		using var context = new VulkanContext(enableValidation: true);
		var (vk, device) = (context.Vk, context.Device);

		BufferCreateInfo bufferInfo = new()
		{
			SType = StructureType.BufferCreateInfo,
			Size = 256,
			Usage = BufferUsageFlags.TransferDstBit,
			SharingMode = SharingMode.Exclusive,
		};
		vk.CreateBuffer(device, in bufferInfo, null, out var buffer).ShouldBe(Result.Success);
		vk.GetBufferMemoryRequirements(device, buffer, out var needs);
		MemoryAllocateInfo memoryInfo = new()
		{
			SType = StructureType.MemoryAllocateInfo,
			AllocationSize = needs.Size,
			MemoryTypeIndex = (uint)BitOperations.TrailingZeroCount(needs.MemoryTypeBits), // any kind will do
		};
		vk.AllocateMemory(device, in memoryInfo, null, out var memory).ShouldBe(Result.Success);
		vk.BindBufferMemory(device, buffer, memory, 0).ShouldBe(Result.Success);

		CommandPoolCreateInfo poolInfo = new() { SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = context.GraphicsFamily };
		vk.CreateCommandPool(device, in poolInfo, null, out var pool).ShouldBe(Result.Success);
		CommandBufferAllocateInfo commandsInfo = new()
		{
			SType = StructureType.CommandBufferAllocateInfo,
			CommandPool = pool,
			Level = CommandBufferLevel.Primary,
			CommandBufferCount = 1,
		};
		vk.AllocateCommandBuffers(device, in commandsInfo, out var commands).ShouldBe(Result.Success);

		CommandBufferBeginInfo begin = new() { SType = StructureType.CommandBufferBeginInfo };
		vk.BeginCommandBuffer(commands, in begin).ShouldBe(Result.Success);
		vk.CmdFillBuffer(commands, buffer, 0, Vk.WholeSize, 1);
		vk.CmdFillBuffer(commands, buffer, 0, Vk.WholeSize, 2);
		vk.EndCommandBuffer(commands).ShouldBe(Result.Success);

		vk.DestroyCommandPool(device, pool, null);
		vk.DestroyBuffer(device, buffer, null);
		vk.FreeMemory(device, memory, null);
	}
}
