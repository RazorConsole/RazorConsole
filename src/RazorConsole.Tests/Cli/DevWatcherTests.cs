// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Cli.Dev;

namespace RazorConsole.Tests.Cli;

/// <summary>
/// The watcher reports the files a build reads, in the project and the projects it references.
/// </summary>
public sealed class DevWatcherTests : IDisposable
{
    // The real path: on macOS the temporary directory is behind a symbolic link.
    private readonly string _root = Directory.CreateTempSubdirectory("rc-dev-").FullName;

    [Theory]
    [InlineData("Counter.razor", true)]
    [InlineData("Pages/Home.razor.cs", true)]
    [InlineData("App.csproj", true)]
    [InlineData("appsettings.Development.json", true)]
    [InlineData("Properties/launchSettings.json", true)]
    [InlineData("state.json", false)]
    [InlineData("app.log", false)]
    [InlineData("obj/Debug/App.g.cs", false)]
    [InlineData("bin/Debug/appsettings.json", false)]
    [InlineData(".git/x.cs", false)]
    [InlineData(".#Counter.razor", false)]
    public void OnlySourceFilesCount(string path, bool expected)
        => DevWatcher.IsSource(_root, Path.Combine([_root, .. path.Split('/')])).ShouldBe(expected);

    [Fact]
    public void ReferencedProjects_AreWatchedToo()
    {
        Write("App/App.csproj", """<Project><ItemGroup><ProjectReference Include="..\Lib\Lib.csproj" /><ProjectReference Include="$(Other)\X.csproj" /></ItemGroup></Project>""");
        Write("Lib/Lib.csproj", """<Project><ItemGroup><ProjectReference Include="../App/App.csproj;" /><ProjectReference Include="../Core/Core.csproj" /></ItemGroup></Project>""");
        Write("Core/Core.csproj", "<not xml");
        string[] expected = [Path.Combine(_root, "App"), Path.Combine(_root, "Lib"), Path.Combine(_root, "Core")];

        DevWatcher.ProjectDirectories(Path.Combine(_root, "App")).ShouldBe(expected, ignoreOrder: true);
        DevWatcher.ProjectDirectories(Path.Combine(_root, "App", "App.csproj")).ShouldBe(expected, ignoreOrder: true);
    }

    [Fact]
    public async Task ReportsAChange_ButNotGeneratedFiles()
    {
        Write("App.csproj", "<Project />");
        Write("obj/x.cs", string.Empty);
        var changed = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = DevWatcher.ForProject(_root, files => changed.TrySetResult(files), TimeProvider.System);

        Write("obj/x.cs", "changed");
        Write("Counter.razor", "changed");

        var files = await changed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        files.Select(Path.GetFileName).ShouldContain("Counter.razor");
        files.Select(Path.GetFileName).ShouldNotContain("x.cs");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string text)
    {
        var file = Path.Combine([_root, .. path.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }
}
