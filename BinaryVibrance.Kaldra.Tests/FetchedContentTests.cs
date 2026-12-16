using System.Collections.Concurrent;
using System.Text;

using BinaryVibrance.Kaldra.Core.Hosting;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>An app's content on a host that has to fetch it: what's fetched ahead can be opened at once, and the rest waits to be asked for.</summary>
public class FetchedContentTests
{
	private const string Manifest = "aa=|10|Ahead|models/door.glb\r\nbb=|500|OnDemand|music/theme.ogg\r\ncc=|7|Ahead|it's here/a b.txt\r\n";

	private readonly ConcurrentQueue<(string Path, string Hash)> _asked = [];

	private FetchedContent Content(string manifest = Manifest) => new(manifest, file =>
	{
		_asked.Enqueue((file.Path, file.Hash));
		return Task.FromResult(Encoding.UTF8.GetBytes(file.Path));
	});

	[Test]
	public async Task What_is_fetched_ahead_opens_at_once()
	{
		var content = Content();
		content.AheadSize.ShouldBe(17);
		await content.FetchAheadAsync();

		_asked.ShouldBe([("models/door.glb", "aa="), ("it's here/a b.txt", "cc=")], ignoreOrder: true);
		using var reader = new StreamReader(content.Open("it's here/a b.txt"));
		reader.ReadToEnd().ShouldBe("it's here/a b.txt");
		(await content.ReadAsync("models/door.glb")).ShouldBe("models/door.glb"u8.ToArray());
		_asked.Count.ShouldBe(2);
	}

	[Test]
	public async Task What_is_on_demand_is_fetched_when_read_and_says_so_when_opened()
	{
		var content = Content();
		await content.FetchAheadAsync();

		Should.Throw<InvalidOperationException>(() => content.Open("music/theme.ogg")).Message.ShouldContain("ReadContentAsync");
		(await content.ReadAsync("music/theme.ogg")).ShouldBe("music/theme.ogg"u8.ToArray());
		_asked.ShouldContain(("music/theme.ogg", "bb="));
	}

	[Test]
	public async Task A_file_the_app_lacks_is_not_found_as_on_any_host()
	{
		var content = Content();
		await content.FetchAheadAsync();

		Should.Throw<FileNotFoundException>(() => content.Open("Models/door.glb"));
		await Should.ThrowAsync<FileNotFoundException>(() => content.ReadAsync("missing"));
	}

	[Test]
	public async Task A_fetch_that_fails_fails_the_lot_and_stops_asking()
	{
		var asked = 0;
		var content = new FetchedContent(string.Join('\n', Enumerable.Range(0, 100).Select(i => $"h|1|Ahead|{i}")), _ =>
		{
			Interlocked.Increment(ref asked);
			return Task.FromException<byte[]>(new IOException("gone"));
		});

		(await Should.ThrowAsync<IOException>(() => content.FetchAheadAsync())).Message.ShouldBe("gone");
		asked.ShouldBeLessThan(100);
	}

	[Test]
	public async Task An_app_with_no_content_fetches_nothing()
	{
		await Content("").FetchAheadAsync();
		_asked.ShouldBeEmpty();
	}

	[Test]
	public void A_load_that_means_nothing_is_refused() =>
		Should.Throw<FormatException>(() => Content("aa=|10|Later|models/door.glb")).Message.ShouldContain("OnDemand");
}
