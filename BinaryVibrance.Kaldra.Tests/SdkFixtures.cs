using System.Diagnostics;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// The apps under <c>SdkFixtures</c>, each its own project in no solution, which the SDK tests build through the Kaldra
/// SDK with the dotnet CLI.
/// </summary>
internal static class SdkFixtures
{
	// The test run's own configuration, the folder above the target framework's: BinaryVibrance.Kaldra.Tests\bin\<Configuration>\net11.0.
	public static string Configuration =>
		Path.GetFileName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)))!;

	// The directory of the fixture called name.
	public static string Fixture(string name) =>
		Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "SdkFixtures", name));

	// Run the dotnet CLI in `directory` and return its exit code and everything it wrote. MSBuild's own environment, which
	// a test host started by an MSBuild-driven command can inherit, is dropped, so the child resolves its SDK afresh.
	public static (int ExitCode, string Output) Dotnet(string directory, params string[] arguments)
	{
		var info = new ProcessStartInfo("dotnet")
		{
			WorkingDirectory = directory,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};
		foreach (var argument in arguments)
			info.ArgumentList.Add(argument);
		foreach (var name in info.Environment.Keys.Where(k => k.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToList())
			info.Environment.Remove(name);

		using var process = Process.Start(info) ?? throw new InvalidOperationException("could not start dotnet");
		var stdout = process.StandardOutput.ReadToEndAsync();
		var stderr = process.StandardError.ReadToEndAsync();
		if (!process.WaitForExit(TimeSpan.FromMinutes(10)))
		{
			process.Kill(entireProcessTree: true);
			throw new TimeoutException($"dotnet {string.Join(' ', arguments)} ran past ten minutes.");
		}
		return (process.ExitCode, stdout.Result + stderr.Result);
	}
}
