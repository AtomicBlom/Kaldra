using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// The diagnostics seam. The engine's warnings used to go straight to stdout, which a windowed app has no way to
/// read — so what matters here is that an app can redirect them, and that the default still formats sensibly for the
/// console when nobody has.
/// </summary>
// KaldraLog.Sink is process-wide, so these cannot share the process with tests that log: a concurrent engine warning
// would land in this class's capture, and this class's redirect would swallow that engine's diagnostics.
[NotInParallel]
public class KaldraLogTests
{
	// Every test that sets the sink restores it, so a redirect here does not outlive the test that installed it.
	private static List<(KaldraLogLevel Level, string Message)> Capture(Action body)
	{
		var captured = new List<(KaldraLogLevel, string)>();
		var previous = KaldraLog.Sink;
		try
		{
			KaldraLog.Sink = (level, message) => captured.Add((level, message));
			body();
		}
		finally
		{
			KaldraLog.Sink = previous;
		}
		return captured;
	}

	[Test]
	public void A_sink_receives_every_level_with_the_message_unformatted()
	{
		// The sink gets the raw message, not the console's "[kaldra] warning: " dressing — an app routing these into
		// its own logger supplies its own prefixes and severity mapping.
		var captured = Capture(() =>
		{
			KaldraLog.Info("up on device X");
			KaldraLog.Warning("pass 'ghost' may be dead");
			KaldraLog.Error("device removed");
		});

		captured.Count.ShouldBe(3);
		captured[0].ShouldBe((KaldraLogLevel.Info, "up on device X"));
		captured[1].ShouldBe((KaldraLogLevel.Warning, "pass 'ghost' may be dead"));
		captured[2].ShouldBe((KaldraLogLevel.Error, "device removed"));
	}

	[Test]
	public void Clearing_the_sink_restores_the_console_default()
	{
		// The tests keep a sink of their own there (UnheardErrors), as an app may.
		var previous = KaldraLog.Sink;
		try
		{
			KaldraLog.Sink = null;
			Should.NotThrow(() => KaldraLog.Info("goes to the console"));
		}
		finally
		{
			KaldraLog.Sink = previous;
		}
	}

	[Test]
	public void The_dead_pass_warning_reaches_the_sink()
	{
		// The end-to-end reason the seam exists: a derive-time warning an app can actually surface.
		var captured = Capture(() =>
			GraphSchedule.Derive(RenderGraph.Define(g =>
			{
				var world = g.Domain("world", 320, 180);
				var used = world.Color("used", Format.Rgba8Srgb);
				var wasted = world.Color("wasted", Format.Rgba8Srgb);
				g.Pass("dead").Writes(wasted);
				g.Pass("real").Writes(used);
				g.Present(g.Backbuffer);
				g.Pass("blit").Samples(used).Writes(g.Backbuffer);
			})));

		captured.ShouldContain(m => m.Level == KaldraLogLevel.Warning && m.Message.Contains("dead"));
	}
}
