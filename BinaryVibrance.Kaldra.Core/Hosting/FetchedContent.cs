using System.Collections.Concurrent;
using System.Globalization;

namespace BinaryVibrance.Kaldra.Core.Hosting;

/// <summary>
/// An app's packaged content on a host that can only fetch it, as the browser's does, and not read it where it stands.
/// <see cref="FetchAheadAsync"/> fetches it all before the app loads and holds it, so <see cref="Open"/> can answer at once, as
/// <see cref="KaldraApplication.OpenContent"/> must. What the app lists as <c>Load="OnDemand"</c> is left until
/// <see cref="ReadAsync"/> asks for it, and isn't held after.
/// <para>
/// What there is to fetch comes from the manifest the Kaldra SDK builds into the app: a line to each file, of its SHA-256
/// hash in base64, its size in bytes, <c>Ahead</c> or <c>OnDemand</c>, and its path, with a <c>|</c> between them.
/// </para>
/// </summary>
public sealed class FetchedContent
{
	/// <summary>The manifest's name among the app assembly's resources.</summary>
	public const string ManifestName = "KaldraContent.manifest";

	// As many as a browser asks one server for at once over HTTP/1.1, with a couple to spare over HTTP/2.
	private const int FetchesAtOnce = 8;

	private readonly Dictionary<string, FetchedContentFile> _files;
	private readonly ConcurrentDictionary<string, byte[]> _held = [];
	private readonly Func<FetchedContentFile, Task<byte[]>> _fetch;

	/// <param name="manifest">The manifest's text.</param>
	/// <param name="fetch">Fetches a file.</param>
	public FetchedContent(string manifest, Func<FetchedContentFile, Task<byte[]>> fetch)
	{
		_fetch = fetch;
		_files = manifest.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Parse).ToDictionary(file => file.Path);
	}

	/// <summary>How many bytes <see cref="FetchAheadAsync"/> fetches.</summary>
	public long AheadSize => _files.Values.Where(file => !file.IsOnDemand).Sum(file => (long)file.Size);

	/// <summary>Fetches everything the app doesn't want left until it's asked for. Fails with the first file that can't be had.</summary>
	public async Task FetchAheadAsync()
	{
		var wanted = new ConcurrentQueue<FetchedContentFile>(_files.Values.Where(file => !file.IsOnDemand));
		await Task.WhenAll(Enumerable.Range(0, Math.Min(FetchesAtOnce, wanted.Count)).Select(async _ =>
		{
			try
			{
				while (wanted.TryDequeue(out var file))
					_held[file.Path] = await _fetch(file);
			}
			catch
			{
				wanted.Clear(); // the app can't start without it, so the rest needn't come
				throw;
			}
		}));
	}

	/// <summary>Opens a file fetched ahead.</summary>
	/// <exception cref="FileNotFoundException">The app has no such file.</exception>
	/// <exception cref="InvalidOperationException">The file is one to fetch on demand, which <see cref="ReadAsync"/> does.</exception>
	public Stream Open(string path)
	{
		var file = Find(path);
		return _held.TryGetValue(path, out var bytes)
			? new MemoryStream(bytes, writable: false)
			: throw new InvalidOperationException(file.IsOnDemand
				? $"The content at '{path}' is listed as Load=\"OnDemand\", and this host has to fetch it: read it with ReadContentAsync, or drop the Load to have it fetched before the app loads."
				: $"The content at '{path}' hasn't been fetched yet.");
	}

	/// <summary>Reads a whole file, fetching it if it wasn't fetched ahead.</summary>
	/// <exception cref="FileNotFoundException">The app has no such file.</exception>
	public async Task<byte[]> ReadAsync(string path)
	{
		var file = Find(path);
		return _held.TryGetValue(path, out var bytes) ? [.. bytes] : await _fetch(file);
	}

	private FetchedContentFile Find(string path) =>
		_files.TryGetValue(path, out var file) ? file : throw new FileNotFoundException($"The app has no content at '{path}'.", path);

	private static FetchedContentFile Parse(string line) => line.Split('|') switch
	{
		[var hash, var size, "Ahead", var path] => new FetchedContentFile(path, hash, int.Parse(size, CultureInfo.InvariantCulture), IsOnDemand: false),
		[var hash, var size, "OnDemand", var path] => new FetchedContentFile(path, hash, int.Parse(size, CultureInfo.InvariantCulture), IsOnDemand: true),
		_ => throw new FormatException($"'{line}' isn't a line of a content manifest. KaldraContent's Load may be Ahead or OnDemand."),
	};
}
