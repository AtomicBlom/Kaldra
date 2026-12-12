using System.Text.Json;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// The Kaldra SDK's <c>UseVysara</c> switch gives an app Vysara's XAML, not only its runtime. Built through the SDK from
/// source, an app with a <c>.xaml</c> view gets the view's typed tree generated and can run it; a XAML error fails the
/// build at the <c>.xaml</c>'s own file and line; and the views are <c>dotnet watch</c> inputs, which is what XAML Hot
/// Reload runs on. A view under a folder the app keeps out of its items (<c>DefaultItemExcludes</c>), as a game keeps
/// out the Kaldra submodule beneath it, stays out of its XAML too: the app's fixture holds a broken one there. The apps are
/// the fixtures under <c>SdkFixtures</c>, each its own project, built with the test run's own configuration so their
/// Kaldra references are the ones this run already built. The packaged SDK points the same switch at the Vysara package,
/// which carries the same generator and <c>.xaml</c> registration; no test here builds against packages.
/// </summary>
[NotInParallel] // the fixtures build against the same referenced projects
public class SdkXamlTests
{
	[Test]
	public void An_app_that_turns_Vysara_on_gets_its_xaml_views_generated()
	{
		var app = SdkFixtures.Fixture("XamlApp");
		var (build, buildOutput) = SdkFixtures.Dotnet(app, "build", "XamlApp.csproj", "-c", SdkFixtures.Configuration, "-nologo");
		build.ShouldBe(0, "the fixture app failed to build:\n" + buildOutput);

		// The generator wrote the view's half of the partial class...
		Directory.GetFiles(Path.Combine(app, "obj", SdkFixtures.Configuration), "XamlApp.Views.HelloView.g.cs", SearchOption.AllDirectories)
			.ShouldNotBeEmpty("Vysara's generator wrote no XamlApp.Views.HelloView.g.cs");

		// ...and the app runs it: the typed x:Name field holds what the XAML set.
		var (run, runOutput) = SdkFixtures.Dotnet(app, Path.Combine(app, "bin", SdkFixtures.Configuration, "net11.0", "XamlApp.dll"));
		run.ShouldBe(0, runOutput);
		runOutput.ShouldContain("Hello from XAML");
	}

	[Test]
	public void A_xaml_error_fails_the_build_at_the_views_file_and_line()
	{
		var app = SdkFixtures.Fixture("BrokenXamlApp");
		var (exit, output) = SdkFixtures.Dotnet(app, "build", "BrokenXamlApp.csproj", "-c", SdkFixtures.Configuration, "-nologo");
		exit.ShouldNotBe(0, "a view with an unknown element built");
		output.ShouldContain(Path.Combine("Views", "BrokenView.xaml") + "(7,3): error VYSARA003");
	}

	[Test]
	public void An_apps_xaml_views_are_dotnet_watch_inputs_for_hot_reload()
	{
		var app = SdkFixtures.Fixture("XamlApp");
		var (exit, output) = SdkFixtures.Dotnet(app, "msbuild", "XamlApp.csproj", "-getItem:Watch", "-getItem:AdditionalFiles", "-nologo");
		exit.ShouldBe(0, output);

		using var json = JsonDocument.Parse(output);
		var items = json.RootElement.GetProperty("Items");
		var view = Path.Combine(app, "Views", "HelloView.xaml");
		foreach (var kind in new[] { "Watch", "AdditionalFiles" })
			items.GetProperty(kind).EnumerateArray().Select(i => i.GetProperty("FullPath").GetString())
				.ShouldContain(view, $"HelloView.xaml is not one of the app's {kind} items");
	}
}
