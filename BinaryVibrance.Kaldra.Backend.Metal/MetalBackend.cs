using System.Runtime.CompilerServices;

using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Hosting;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The Metal <see cref="IRenderBackend"/>, for iOS, iPadOS and macOS. It registers itself only where the system has a
/// Metal device, so on any other system the assembly can be referenced and simply offers nothing.
/// </summary>
public sealed class MetalBackend : IRenderBackend
{
#pragma warning disable CA2255
	[ModuleInitializer]
	internal static void Register()
	{
		if (IsSupported())
			Backends.Register(new MetalBackend());
	}
#pragma warning restore CA2255

	public string Name => "Metal";

	// An Apple system, with a GPU Metal will hand out.
	private static bool IsSupported()
	{
		if (!(OperatingSystem.IsIOS() || OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst() || OperatingSystem.IsTvOS()))
			return false;
		var device = MtlDevice.CreateSystemDefault();
		ObjC.Release(device.Handle);
		return device.Handle != 0;
	}

	public IEngine Create(object surface, int width, int height, EngineSettings settings)
	{
		ArgumentNullException.ThrowIfNull(surface);
		ArgumentNullException.ThrowIfNull(settings);
		if (surface is OffscreenSurface)
			throw new NotSupportedException("The Metal backend has no offscreen path: it presents into a CAMetalLayer.");
		if (surface is not MetalSurface metalSurface)
			throw new ArgumentException($"The Metal backend needs a {nameof(MetalSurface)} (the host's CAMetalLayer); got {surface.GetType().Name}.", nameof(surface));

		if (settings is not MetalEngineSettings metalSettings)
		{
			metalSettings = new MetalEngineSettings();
			settings.CopyBaseSettingsTo(metalSettings);
		}
		return new MetalEngine(metalSurface, width, height, metalSettings);
	}
}
