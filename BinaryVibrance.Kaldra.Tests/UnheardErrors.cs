using System.Collections.Concurrent;
using BinaryVibrance.Kaldra.Core.Diagnostics;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// Fails a test in which an engine reported an error that the test wasn't listening for. What a validation layer finds goes
/// to <see cref="KaldraLog"/>, and only a test that puts a sink of its own there can assert on it: in any other, the error
/// would be printed and the test would pass.
/// </summary>
internal static class UnheardErrors
{
	private static readonly ConcurrentQueue<string> Errors = new();

	/// <summary>Become the log's sink, which a test with one of its own puts back when it is done.</summary>
	internal static void Listen() => KaldraLog.Sink = (level, message) =>
	{
		if (level == KaldraLogLevel.Error)
			Errors.Enqueue(message);
		(level == KaldraLogLevel.Info ? Console.Out : Console.Error).WriteLine($"[kaldra] {level}: {message}");
	};

	// The tests that bring an engine up run one at a time with nothing beside them, so an error is the test's that just ended.
	[AfterEvery(HookType.Test)]
	public static void Fail_the_test_that_missed_one()
	{
		List<string> errors = [];
		while (Errors.TryDequeue(out var error))
			errors.Add(error);
		errors.ShouldBeEmpty("An engine reported errors that this test wasn't listening for.");
	}
}
