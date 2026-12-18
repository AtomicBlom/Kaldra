using BinaryVibrance.Kaldra.Core.Hosting;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>Metal's engine settings, extending the neutral <see cref="EngineSettings"/>.</summary>
public sealed class MetalEngineSettings : EngineSettings
{
	public MetalEngineSettings() => PreferredBackend = "Metal";

	/// <summary>
	/// Directory the backend resolves an app's logical shader names against: <c>"fullscreen"</c> becomes
	/// <c>&lt;ShaderDirectory&gt;/fullscreen.metal</c>. Defaults to a <c>shaders</c> folder next to the executable, where a
	/// Content-mode build with <c>KaldraEmitMetal</c> puts them. An iOS app carries its shaders embedded instead, and finds
	/// them through <see cref="ShaderResolver"/>.
	/// </summary>
	public string ShaderDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "shaders");

	/// <summary>
	/// Resolves an app shader's artifact (a <c>.metal</c> source or its <c>.metal.json</c> reflection sidecar) that is
	/// neither embedded in the backend nor under <see cref="ShaderDirectory"/>, by file name, or null when there is
	/// none.
	/// </summary>
	public Func<string, byte[]?>? ShaderResolver { get; set; }
}
