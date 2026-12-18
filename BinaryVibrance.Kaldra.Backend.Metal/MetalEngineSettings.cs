using BinaryVibrance.Kaldra.Core.Hosting;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>Metal's engine settings, extending the neutral <see cref="EngineSettings"/>.</summary>
public sealed class MetalEngineSettings : EngineSettings
{
	public MetalEngineSettings() => PreferredBackend = "Metal";

	/// <summary>
	/// Resolves an app shader's artifact (a <c>.metal</c> source or its <c>.metal.json</c> reflection sidecar) by file
	/// name, or null when there is none. The engine's own shaders are embedded in the backend and found without it.
	/// </summary>
	public Func<string, byte[]?>? ShaderResolver { get; set; }
}
