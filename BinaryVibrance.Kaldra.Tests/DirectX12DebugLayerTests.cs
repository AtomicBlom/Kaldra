using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Core.Hosting;

using Silk.NET.Direct3D12;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// The D3D12 debug layer is a switch on the whole process, so a validated engine must turn it off when it goes: left
/// on, it validates every later D3D12 device too, a Vulkan driver's own among them, and raises a native exception on
/// what it finds there. Asked of the device itself, since only a device made under the layer has an info queue.
/// GPU-gated: SKIPPED when DirectX 12 or its debug layer is not usable on this box.
/// </summary>
[NotInParallel] // the layer is process-wide, and another engine's device would hold it on
public class DirectX12DebugLayerTests
{
	[Test]
	public unsafe void The_layer_goes_off_with_the_last_validated_engine()
	{
		var first = Validated();
		using (var second = Validated())
		{
			first.Dispose();

			// Another engine coming up beside the second asks for the layer again, which must not cost the second its device.
			using var third = new DirectX12Context(new DirectX12EngineSettings { EnableValidation = true, GpuBasedValidation = false });
			IsValidated(third).ShouldBeTrue("The layer went off while an engine still used it.");
			second.Device.Handle->GetDeviceRemovedReason().ShouldBe(0, "Turning the layer on again removed a live engine's device.");
		}

		using (var unvalidated = new DirectX12Context(new DirectX12EngineSettings { EnableValidation = false }))
			IsValidated(unvalidated).ShouldBeFalse("The layer outlived the engines that asked for it.");

		using var again = new DirectX12Context(new DirectX12EngineSettings { EnableValidation = true, GpuBasedValidation = false });
		IsValidated(again).ShouldBeTrue("The layer did not come back on for the next validated engine.");
	}

	private static DirectX12Context Validated()
	{
		_ = new DirectX12EngineSettings(); // load the backend so it self-registers (behind its own IsSupported probe)
		if (!Backends.Available.Any(b => b.Name == "DirectX12"))
			throw new TUnit.Core.Exceptions.SkipTestException("DirectX 12 is not available on this box.");

		var context = new DirectX12Context(new DirectX12EngineSettings { EnableValidation = true, GpuBasedValidation = false });
		if (IsValidated(context))
			return context;
		context.Dispose();
		throw new TUnit.Core.Exceptions.SkipTestException("The D3D12 debug layer is not installed on this box.");
	}

	private static unsafe bool IsValidated(DirectX12Context context)
	{
		var id = ID3D12InfoQueue.Guid;
		void* queue = null;
		if (context.Device.Handle->QueryInterface(ref id, ref queue) < 0)
			return false;
		((ID3D12InfoQueue*)queue)->Release();
		return true;
	}
}
