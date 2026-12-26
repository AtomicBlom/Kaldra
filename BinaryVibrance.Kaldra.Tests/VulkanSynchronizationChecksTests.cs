using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Hosting;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// That the validation layer reports a missing barrier when it is given one, once for each setting that
/// <see cref="VulkanSynchronizationChecks"/> turns on. The GPU tests take its silence for a pass, and it is just as silent
/// with its synchronisation checks off, or too old to know them. SKIPPED when Vulkan or its validation layer is not usable
/// on this box.
/// </summary>
[NotInParallel] // KaldraLog.Sink is process-wide, and so is bringing a device up
public class VulkanSynchronizationChecksTests
{
	[Test]
	public void The_layer_reports_a_missing_barrier() => ShouldBeReported(
		FillTwice,
		"Two writes to one buffer with no barrier between them went unreported, so Vulkan's synchronisation checks are off (VK_LAYER_VALIDATE_SYNC).");

	[Test]
	public void The_layer_reports_a_missing_barrier_after_a_shader() => ShouldBeReported(
		FillAfterADispatch,
		"A write to a buffer that a shader had just written, with no barrier between them, went unreported, so Vulkan's synchronisation checks "
		+ "leave out what shaders use (VK_LAYER_SYNCVAL_SHADER_ACCESSES_HEURISTIC, which an older validation layer doesn't know).");

	/// <summary>Write one buffer twice by <paramref name="writeTwice"/>, and expect the layer to call it a hazard.</summary>
	private static void ShouldBeReported(Action<VulkanContext, Buffer> writeTwice, string otherwise)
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
			using var context = new VulkanContext(enableValidation: true);
			WithABuffer(context, writeTwice);
		}
		finally
		{
			KaldraLog.Sink = previous;
		}

		if (messages.Any(m => m.Contains("VK_LAYER_KHRONOS_validation is unavailable")))
			throw new TUnit.Core.Exceptions.SkipTestException("The Vulkan validation layer is not installed on this box.");
		messages.Any(m => m.Contains("WRITE_AFTER_WRITE")).ShouldBeTrue(otherwise + " The layer said:\n  " + string.Join("\n  ", messages));
	}

	private static void FillTwice(VulkanContext context, Buffer buffer) => Record(context, commands =>
	{
		context.Vk.CmdFillBuffer(commands, buffer, 0, Vk.WholeSize, 1);
		context.Vk.CmdFillBuffer(commands, buffer, 0, Vk.WholeSize, 2);
	});

	private static unsafe void FillAfterADispatch(VulkanContext context, Buffer buffer)
	{
		var (vk, device) = (context.Vk, context.Device);

		DescriptorSetLayoutBinding binding = new()
		{
			Binding = 0,
			DescriptorType = DescriptorType.StorageBuffer,
			DescriptorCount = 1,
			StageFlags = ShaderStageFlags.ComputeBit,
		};
		DescriptorSetLayoutCreateInfo setLayoutInfo = new() { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 1, PBindings = &binding };
		vk.CreateDescriptorSetLayout(device, in setLayoutInfo, null, out var setLayout).ShouldBe(Result.Success);
		PipelineLayoutCreateInfo layoutInfo = new() { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout };
		vk.CreatePipelineLayout(device, in layoutInfo, null, out var layout).ShouldBe(Result.Success);

		DescriptorPoolSize poolSize = new() { Type = DescriptorType.StorageBuffer, DescriptorCount = 1 };
		DescriptorPoolCreateInfo poolInfo = new() { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 1, PPoolSizes = &poolSize };
		vk.CreateDescriptorPool(device, in poolInfo, null, out var pool).ShouldBe(Result.Success);
		DescriptorSetAllocateInfo setInfo = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = pool, DescriptorSetCount = 1, PSetLayouts = &setLayout };
		vk.AllocateDescriptorSets(device, in setInfo, out var set).ShouldBe(Result.Success);
		DescriptorBufferInfo counters = new() { Buffer = buffer, Range = Vk.WholeSize };
		WriteDescriptorSet write = new()
		{
			SType = StructureType.WriteDescriptorSet,
			DstSet = set,
			DstBinding = 0,
			DescriptorCount = 1,
			DescriptorType = DescriptorType.StorageBuffer,
			PBufferInfo = &counters,
		};
		vk.UpdateDescriptorSets(device, 1, in write, 0, null);

		// A shader that writes one storage buffer, whose one entry point slangc names main
		var spirv = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "shaders", "plain_accumulate.spv"));
		ShaderModule module;
		fixed (byte* code = spirv)
		{
			ShaderModuleCreateInfo moduleInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)spirv.Length, PCode = (uint*)code };
			vk.CreateShaderModule(device, in moduleInfo, null, out module).ShouldBe(Result.Success);
		}
		Pipeline pipeline;
		fixed (byte* entry = "main"u8)
		{
			ComputePipelineCreateInfo pipelineInfo = new()
			{
				SType = StructureType.ComputePipelineCreateInfo,
				Stage = new() { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = entry },
				Layout = layout,
			};
			vk.CreateComputePipelines(device, default, 1, in pipelineInfo, null, out pipeline).ShouldBe(Result.Success);
		}

		Record(context, commands =>
		{
			vk.CmdBindPipeline(commands, PipelineBindPoint.Compute, pipeline);
			vk.CmdBindDescriptorSets(commands, PipelineBindPoint.Compute, layout, 0, 1, in set, 0, null);
			vk.CmdDispatch(commands, 1, 1, 1);
			vk.CmdFillBuffer(commands, buffer, 0, Vk.WholeSize, 2);
		});

		vk.DestroyPipeline(device, pipeline, null);
		vk.DestroyShaderModule(device, module, null);
		vk.DestroyDescriptorPool(device, pool, null);
		vk.DestroyPipelineLayout(device, layout, null);
		vk.DestroyDescriptorSetLayout(device, setLayout, null);
	}

	private static unsafe void WithABuffer(VulkanContext context, Action<VulkanContext, Buffer> use)
	{
		var (vk, device) = (context.Vk, context.Device);
		BufferCreateInfo bufferInfo = new()
		{
			SType = StructureType.BufferCreateInfo,
			Size = 256,
			Usage = BufferUsageFlags.TransferDstBit | BufferUsageFlags.StorageBufferBit,
			SharingMode = SharingMode.Exclusive,
		};
		vk.CreateBuffer(device, in bufferInfo, null, out var buffer).ShouldBe(Result.Success);
		vk.GetBufferMemoryRequirements(device, buffer, out var needs);
		MemoryAllocateInfo memoryInfo = new()
		{
			SType = StructureType.MemoryAllocateInfo,
			AllocationSize = needs.Size,
			MemoryTypeIndex = context.FindMemoryType(needs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit),
		};
		vk.AllocateMemory(device, in memoryInfo, null, out var memory).ShouldBe(Result.Success);
		vk.BindBufferMemory(device, buffer, memory, 0).ShouldBe(Result.Success);

		use(context, buffer);

		vk.DestroyBuffer(device, buffer, null);
		vk.FreeMemory(device, memory, null);
	}

	// Recorded and never submitted: the layer compares the commands of one command buffer as they are recorded.
	private static unsafe void Record(VulkanContext context, Action<CommandBuffer> record)
	{
		var (vk, device) = (context.Vk, context.Device);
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
		record(commands);
		vk.EndCommandBuffer(commands).ShouldBe(Result.Success);
		vk.DestroyCommandPool(device, pool, null);
	}
}
