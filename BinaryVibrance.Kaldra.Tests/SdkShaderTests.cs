namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// The Kaldra SDK compiles a project's shaders again when what a compile is given changes, not only when a file it reads
/// is newer than what it made. An app pointed at another Kaldra checkout (<c>KaldraSource</c>) gets that checkout's
/// include directory, whose header can be older than every shader the last build made; each shader is compiled against
/// it all the same. A build with nothing changed compiles nothing. The app is the <c>ShaderApp</c> fixture, given its
/// include directory on the command line; the tests write the directories under its <c>obj</c> folder.
/// </summary>
[NotInParallel] // the tests build the one fixture into its one obj folder
public class SdkShaderTests
{
	[Test]
	public void A_build_against_another_include_directory_compiles_the_shaders_again()
	{
		var app = Fresh();
		var first = IncludeDirectory(app, "first", "0.25");
		var second = IncludeDirectory(app, "second", "0.75");

		Build(app, first);
		Wgsl(app).ShouldContain("vec4<f32>(0.25f");

		Build(app, second);
		Wgsl(app).ShouldContain("vec4<f32>(0.75f", customMessage: "the shader kept what it was compiled to against the first include directory");
	}

	[Test]
	public void A_build_with_nothing_changed_compiles_no_shader()
	{
		var app = Fresh();
		var include = IncludeDirectory(app, "only", "0.25");
		Build(app, include);
		var made = Directory.GetFiles(Shaders(app)).ToDictionary(file => file, File.GetLastWriteTimeUtc);

		var output = Build(app, include);
		output.ShouldNotContain("Slang -> ", customMessage: "a shader was compiled again with nothing changed");
		foreach (var (file, time) in made)
			File.GetLastWriteTimeUtc(file).ShouldBe(time, $"{Path.GetFileName(file)} was written again with nothing changed");
	}

	// The fixture with nothing an earlier run left: no shaders made and no include directories
	private static string Fresh()
	{
		var app = SdkFixtures.Fixture("ShaderApp");
		foreach (var directory in new[] { Shaders(app), Path.Combine(app, "obj", "includes") })
		{
			if (Directory.Exists(directory))
				Directory.Delete(directory, recursive: true);
		}
		return app;
	}

	// An include directory under the fixture's obj folder whose header defines FIXTURE_TINT, the red the fixture's shader
	// returns, as tint. The header is dated a day back, older than anything a build makes, as the header of a checkout
	// last changed before the app's last build is.
	private static string IncludeDirectory(string app, string name, string tint)
	{
		var directory = Path.Combine(app, "obj", "includes", name);
		Directory.CreateDirectory(directory);
		var header = Path.Combine(directory, "fixture_tint.module.slang");
		File.WriteAllText(header, $"#define FIXTURE_TINT {tint}\n");
		File.SetLastWriteTimeUtc(header, DateTime.UtcNow.AddDays(-1));
		return directory;
	}

	// Build the fixture as an ordinary build does, against the include directory given, and return what the build wrote
	private static string Build(string app, string includeDirectory)
	{
		var (exit, output) = SdkFixtures.Dotnet(app, "build", "ShaderApp.csproj", "-nologo", "-p:KaldraShaderIncludeDir=" + includeDirectory);
		exit.ShouldBe(0, "the fixture failed to build:\n" + output);
		return output;
	}

	private static string Shaders(string app) => Path.Combine(app, "obj", "shaders");

	private static string Wgsl(string app) => File.ReadAllText(Path.Combine(Shaders(app), "tint.wgsl"));
}
