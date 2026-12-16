using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace BinaryVibrance.Kaldra.Backend.DirectX12;

/// <summary>
/// The D3D12 debug layer, held on for as long as any validated engine lives. The layer is a switch on the whole
/// process, not on a device, so left on it also validates D3D12 devices that are not Kaldra's. A Vulkan driver may
/// present through one (Qualcomm's Adreno driver does), and the layer raises a native exception on what it counts as
/// corruption there, which takes the process down from inside a Vulkan call.
/// <para>
/// The holders are counted because the switch must not move under a live engine: turned on while a device made
/// without it (or since it went off) is alive, it costs that device or makes D3D12 refuse the next one.
/// </para>
/// </summary>
internal static unsafe class DirectX12DebugLayer
{
	private static readonly Lock Gate = new();
	private static int _holders;

	/// <summary>Turn the layer on (a no-op when another engine already has). Call before creating the device.</summary>
	public static void Acquire(ComPtr<ID3D12Debug> debug)
	{
		lock (Gate)
		{
			debug.EnableDebugLayer();
			_holders++;
		}
	}

	/// <summary>
	/// Turn the layer off once its last holder lets go. Call after releasing the device: D3D12 only acts on it when
	/// the adapter has no device left. A Windows too old for <c>ID3D12Debug4</c> cannot turn the layer off, and keeps it.
	/// </summary>
	public static void Release(ComPtr<ID3D12Debug> debug)
	{
		lock (Gate)
		{
			if (--_holders > 0)
				return;
			if (debug.QueryInterface(out ComPtr<ID3D12Debug4> debug4) >= 0 && debug4.Handle is not null)
			{
				debug4.DisableDebugLayer();
				debug4.Dispose();
			}
		}
	}
}
