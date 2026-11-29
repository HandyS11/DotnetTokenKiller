using DotnetTokenKiller.Application.Integration;
using FluentAssertions;

namespace DotnetTokenKiller.Application.Tests.Integration;

/// <summary>
/// <c>--uninstall</c> recognizes the whole-file bodies released dtk versions wrote for Cursor, Windsurf and Aider, and
/// the hash lists in <see cref="IntegrationInstructions"/> stay complete when that text changes.
/// </summary>
public sealed class ReleasedOwnedFileHashesTests : IDisposable
{
    /// <summary>The Windsurf rule and Aider instructions file dtk 0.7.0 through 0.8.0 wrote, byte for byte.</summary>
    private const string V080MarkdownRule =
        """
        # DotnetTokenKiller (dtk)

        Use `dtk` instead of raw `dotnet` for build, test, restore, clean, format, and list package commands.
        `dtk` filters output to actionable signal only, reducing noise by 50-97%.

        ## Usage

        ```sh
        dtk dotnet build MyProject.slnx
        dtk dotnet test --filter "Category=Unit"
        dtk dotnet restore
        dtk dotnet clean
        dtk dotnet format
        dtk dotnet format --verify-no-changes
        dtk dotnet list package --outdated
        ```

        - All arguments and flags are forwarded to `dotnet` unchanged.
        - Exit codes are preserved — CI pipelines work correctly.
        - Unknown subcommands (e.g. `run`, `publish`) pass through to `dotnet` unchanged.
        """;

    /// <summary>The Cursor rule dtk 0.7.0 through 0.8.0 wrote, byte for byte.</summary>
    private const string V080CursorRule =
        $"""
        ---
        description: Use dtk instead of dotnet for build, test, restore, clean, format, and list package commands
        globs:
          - "**/*.cs"
          - "**/*.csproj"
          - "**/*.slnx"
          - "**/*.sln"
        alwaysApply: false
        ---

        {V080MarkdownRule}
        """;

    /// <summary>The Windsurf rule, Devin rule and Aider instructions file dtk 0.9.0 wrote, byte for byte.</summary>
    private const string V090MarkdownRule =
        """
        # DotnetTokenKiller (dtk)

        Use `dtk` instead of raw `dotnet` for build, test, restore, clean, format, list package, publish, and pack commands.
        `dtk` filters output to actionable signal only, reducing noise by 50-97%.

        ## Usage

        ```sh
        dtk dotnet build MyProject.slnx
        dtk dotnet test --filter "Category=Unit"
        dtk dotnet restore
        dtk dotnet clean
        dtk dotnet format
        dtk dotnet format --verify-no-changes
        dtk dotnet list package --outdated
        dtk dotnet publish -c Release
        dtk dotnet pack
        ```

        - All arguments and flags are forwarded to `dotnet` unchanged.
        - Exit codes are preserved — CI pipelines work correctly.
        - Unknown subcommands (e.g. `run`, `watch`) pass through to `dotnet` unchanged.
        """;

    /// <summary>The Cursor rule dtk 0.9.0 wrote, byte for byte.</summary>
    private const string V090CursorRule =
        $"""
        ---
        description: Use dtk instead of dotnet for build, test, restore, clean, format, list package, publish, and pack commands
        globs:
          - "**/*.cs"
          - "**/*.csproj"
          - "**/*.slnx"
          - "**/*.sln"
        alwaysApply: false
        ---

        {V090MarkdownRule}
        """;

    /// <summary>The Windsurf rule, Devin rule and Aider instructions file dtk 0.10.0 wrote, byte for byte.</summary>
    private const string V0100MarkdownRule =
        """
        # DotnetTokenKiller (dtk)

        Use `dtk` instead of raw `dotnet` for build, test, restore, clean, format, list package, publish, and pack commands.

        ## Usage

        ```sh
        dtk dotnet build MyProject.slnx
        dtk dotnet test --filter "Category=Unit"
        dtk dotnet restore
        dtk dotnet clean
        dtk dotnet format
        dtk dotnet format --verify-no-changes
        dtk dotnet list package --outdated
        dtk dotnet publish -c Release
        dtk dotnet pack
        ```

        - Arguments and flags are forwarded unchanged; `dtk test`, `dtk build` etc. work without `dotnet`.
        - Exit codes are preserved.
        - Unknown subcommands (e.g. `run`, `watch`) and `--format json`/`-getProperty:` output pass through unchanged.
        - Don't pipe dtk output into tail or grep: its last line is the status.
        - `dtk log [build|test]` prints the latest run's raw output instead of re-running: last 100 lines, `--full` for all, `--list`.
        - `dtk pipe <subcommand>` filters stdin. `-q` (any command) prints only the filtered output.
        - Raw output: `DTK_RAW=1` (environment or prefix); a hook that rewrites plain `dotnet …` skips `\dotnet …`, `command dotnet …` and `rtk proxy dotnet …`.
        """;

    /// <summary>The Cursor rule dtk 0.10.0 wrote, byte for byte.</summary>
    private const string V0100CursorRule =
        $"""
        ---
        description: Use dtk instead of dotnet for build, test, restore, clean, format, list package, publish, and pack commands
        globs:
          - "**/*.cs"
          - "**/*.csproj"
          - "**/*.slnx"
          - "**/*.sln"
        alwaysApply: false
        ---

        {V0100MarkdownRule}
        """;

    /// <summary>The Windsurf rule, Devin rule and Aider instructions file dtk 0.11.0 through 0.12.0 wrote, byte for byte.</summary>
    private const string V0110MarkdownRule =
        """
        # DotnetTokenKiller (dtk)

        Use `dtk` instead of raw `dotnet` for build, test, restore, clean, format, list package, publish, pack, tool restore, ef migrations, ef database, stryker, and jb cleanupcode commands.

        ## Usage

        ```sh
        dtk dotnet build MyProject.slnx
        dtk dotnet test --filter "Category=Unit"
        dtk dotnet restore
        dtk dotnet clean
        dtk dotnet format
        dtk dotnet format --verify-no-changes
        dtk dotnet list package --outdated
        dtk dotnet publish -c Release
        dtk dotnet pack
        dtk dotnet tool restore
        dtk dotnet ef migrations add <Name>
        dtk dotnet stryker
        dtk dotnet jb cleanupcode <solution>
        ```

        - Arguments and flags are forwarded unchanged; `dtk test`, `dtk build` etc. work without `dotnet`.
        - Exit codes are preserved.
        - Unknown subcommands (e.g. `run`, `watch`) and `--format json`/`-getProperty:` output pass through unchanged.
        - Don't pipe dtk output into tail or grep: its last line is the status.
        - `dtk log [build|test]` prints the latest run's raw output instead of re-running: last 100 lines, `--full` for all, `--list`.
        - `dtk pipe <subcommand>` filters stdin. `-q` (dotnet subcommands) prints only the filtered output.
        - `--tee <file>` keeps raw output as evidence; `--max-lines N`; for test: `--names`, `--show-output`, `--fail-on-empty`.
        - Raw output: `DTK_RAW=1` (environment or prefix); a hook that rewrites plain `dotnet …` skips `\dotnet …`, `command dotnet …` and `rtk proxy dotnet …`.
        """;

    /// <summary>The Cursor rule dtk 0.11.0 through 0.12.0 wrote, byte for byte.</summary>
    private const string V0110CursorRule =
        $"""
        ---
        description: Use dtk instead of dotnet for build, test, restore, clean, format, list package, publish, pack, tool restore, ef migrations, ef database, stryker, and jb cleanupcode commands
        globs:
          - "**/*.cs"
          - "**/*.csproj"
          - "**/*.slnx"
          - "**/*.sln"
        alwaysApply: false
        ---

        {V0110MarkdownRule}
        """;

    /// <summary>
    /// The hashes of the bodies this dtk writes. When a test pinning one fails, the text changed: if the old body has
    /// shipped in a release, append its hash (the pinned value) to the matching list in
    /// <see cref="IntegrationInstructions"/>, then pin the new one here.
    /// </summary>
    private const string CurrentCursorRuleHash = "75ff179dab5b2c4ab553b69273125331aa1e0fae3c240674585600b192f2d898";

    /// <inheritdoc cref="CurrentCursorRuleHash"/>
    private const string CurrentMarkdownRuleHash = "ad53ff006b103c65995bf35a0972d73bb913e0031fc07eedb0ab6eb45a934460";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dtk-released-hashes-{Guid.NewGuid()}");

    private string ProjectDir => Path.Combine(_tempDir, "project");
    private HomePaths Home => new(Path.Combine(_tempDir, "home"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, true);
        }
    }

    [Fact]
    public void ReleasedHashes_IncludeTheV080Bodies()
    {
        IntegrationInstructions.ReleasedCursorRuleHashes.Should().Contain(UninstallHelpers.HashOwnedFile(V080CursorRule));
        IntegrationInstructions.ReleasedMarkdownRuleHashes.Should().Contain(UninstallHelpers.HashOwnedFile(V080MarkdownRule));
    }

    [Fact]
    public void ReleasedHashes_IncludeTheV090Bodies()
    {
        // The hashes of the files a dtk 0.9.0 built from the v0.9.0 tag wrote, spelled out so a mistake in the bodies
        // above cannot hide behind a list built from the same mistake.
        UninstallHelpers.HashOwnedFile(V090CursorRule)
            .Should().Be("90fe9cc216b6d130483a2e6cb1cdd0c2f56e3e903aa9e4db8a7d90fb2ac50c2f");
        UninstallHelpers.HashOwnedFile(V090MarkdownRule)
            .Should().Be("259680360aae93a3a7aecfd6b079e523175ab967886cf995d6f4446c4ae9be0d");

        IntegrationInstructions.ReleasedCursorRuleHashes.Should().Contain(UninstallHelpers.HashOwnedFile(V090CursorRule));
        IntegrationInstructions.ReleasedMarkdownRuleHashes.Should().Contain(UninstallHelpers.HashOwnedFile(V090MarkdownRule));
    }

    [Fact]
    public void ReleasedHashes_IncludeTheV0100Bodies()
    {
        // The hashes of the files dtk 0.10.0 (the v0.10.0 tag, f0b0a61) wrote, spelled out for the same reason.
        UninstallHelpers.HashOwnedFile(V0100CursorRule)
            .Should().Be("7c369fc9f3989aea48fce6aa9e723267b637808f0844628c3c93089f134a0c7c");
        UninstallHelpers.HashOwnedFile(V0100MarkdownRule)
            .Should().Be("9a4f734ee4318b9b203a5d87532a4fc6c25ce465a8b62fe842f428f3baca54b8");

        IntegrationInstructions.ReleasedCursorRuleHashes.Should().Contain(UninstallHelpers.HashOwnedFile(V0100CursorRule));
        IntegrationInstructions.ReleasedMarkdownRuleHashes.Should().Contain(UninstallHelpers.HashOwnedFile(V0100MarkdownRule));
    }

    [Fact]
    public void ReleasedHashes_IncludeTheV0110Bodies()
    {
        // The hashes of the files the released dtk 0.11.0 and 0.12.0 packages wrote (`dtk init cursor|devin|aider`),
        // spelled out for the same reason; the two versions wrote the same bodies.
        UninstallHelpers.HashOwnedFile(V0110CursorRule)
            .Should().Be("babe8c7a7239929c71117d6e714cb13bdfb2dc5ea1c0a6e1d7f416e1532953d8");
        UninstallHelpers.HashOwnedFile(V0110MarkdownRule)
            .Should().Be("2b666a47044daff019ab67108ae63ee19e8f22085f0af8144a94fbd1b6ba6180");

        IntegrationInstructions.ReleasedCursorRuleHashes.Should().Contain(UninstallHelpers.HashOwnedFile(V0110CursorRule));
        IntegrationInstructions.ReleasedMarkdownRuleHashes.Should().Contain(UninstallHelpers.HashOwnedFile(V0110MarkdownRule));
    }

    [Fact]
    public void ReleasedHashes_IncludeTheV0130Bodies()
    {
        // The hashes of the bodies dtk 0.13.0 wrote (and 0.14.0 will keep writing until the rule changes), spelled out.
        IntegrationInstructions.ReleasedCursorRuleHashes
            .Should().Contain("3d14077e678f27920defe9c78972f564dbdda24d430d299b72fe9ff54bb7ad0f");
        IntegrationInstructions.ReleasedMarkdownRuleHashes
            .Should().Contain("b6a43be3f614927ee2782e216f9a7d3286f6d4a73fc50e4800875d3272e90b4f");
    }

    [Fact]
    public async Task CurrentCursorRule_MatchesThePinnedHash()
    {
        await Cursor(ProjectDir).IntegrateAsync(ProjectDir, false, default);

        var hash = UninstallHelpers.HashOwnedFile(await ReadAsync(Path.Combine(ProjectDir, ".cursor", "rules", "dtk.mdc")));

        hash.Should().Be(CurrentCursorRuleHash,
            "a changed Cursor rule must append the previous body's hash to ReleasedCursorRuleHashes once it has shipped");
    }

    [Fact]
    public async Task CurrentDevinRule_MatchesThePinnedHash()
    {
        await new DevinIntegrator(new HomePaths(Path.Combine(ProjectDir, "no-home"))).IntegrateAsync(ProjectDir, false, default);
        await new AiderIntegrator(Home).IntegrateAsync(ProjectDir, false, default);

        UninstallHelpers.HashOwnedFile(await ReadAsync(Path.Combine(ProjectDir, ".devin", "rules", "dtk.md")))
            .Should().Be(CurrentMarkdownRuleHash,
                "a changed Devin rule must append the previous body's hash to ReleasedMarkdownRuleHashes once it has shipped");
        UninstallHelpers.HashOwnedFile(await ReadAsync(Path.Combine(ProjectDir, ".aider-dtk-instructions.md")))
            .Should().Be(CurrentMarkdownRuleHash,
                "a changed Aider instructions file must append the previous body's hash to ReleasedMarkdownRuleHashes once it has shipped");
    }

    [Theory]
    [InlineData(V080CursorRule)]
    [InlineData(V090CursorRule)]
    [InlineData(V0100CursorRule)]
    public async Task Uninstall_CursorRuleWrittenByAReleasedDtk_IsRemoved(string released)
    {
        var path = await WriteAsync(Path.Combine(ProjectDir, ".cursor", "rules", "dtk.mdc"), released);

        var result = await Cursor(ProjectDir).UninstallAsync(
            ProjectDir, HookScope.Project, new Dictionary<string, string>(), default);

        result.RemovedFiles.Should().Equal(path);
        File.Exists(path).Should().BeFalse();
    }

    [Theory]
    [InlineData(V080MarkdownRule)]
    [InlineData(V090MarkdownRule)]
    [InlineData(V0100MarkdownRule)]
    public async Task Uninstall_WindsurfRuleWrittenByAReleasedDtk_IsRemovedByDevin(string released)
    {
        var path = await WriteAsync(Path.Combine(ProjectDir, ".windsurf", "rules", "dtk.md"), released);

        var result = await new DevinIntegrator(new HomePaths(Path.Combine(ProjectDir, "no-home"))).UninstallAsync(
            ProjectDir, HookScope.Project, new Dictionary<string, string>(), default);

        result.RemovedFiles.Should().Equal(path);
        File.Exists(path).Should().BeFalse();
    }

    [Theory]
    [InlineData(V090MarkdownRule)]
    [InlineData(V0100MarkdownRule)]
    public async Task Uninstall_DevinRuleWrittenByAReleasedDtk_IsRemoved(string released)
    {
        var path = await WriteAsync(Path.Combine(ProjectDir, ".devin", "rules", "dtk.md"), released);

        var result = await new DevinIntegrator(new HomePaths(Path.Combine(ProjectDir, "no-home"))).UninstallAsync(
            ProjectDir, HookScope.Project, new Dictionary<string, string>(), default);

        result.RemovedFiles.Should().Equal(path);
        File.Exists(path).Should().BeFalse();
    }

    [Theory]
    [InlineData(HookScope.Project, V080MarkdownRule)]
    [InlineData(HookScope.Global, V080MarkdownRule)]
    [InlineData(HookScope.Project, V090MarkdownRule)]
    [InlineData(HookScope.Global, V090MarkdownRule)]
    [InlineData(HookScope.Project, V0100MarkdownRule)]
    [InlineData(HookScope.Global, V0100MarkdownRule)]
    internal async Task Uninstall_AiderInstructionsWrittenByAReleasedDtk_AreRemoved(HookScope scope, string released)
    {
        var home = Home;
        var path = await WriteAsync(
            scope == HookScope.Global ? home.AiderInstructionsPath : Path.Combine(ProjectDir, ".aider-dtk-instructions.md"),
            released.ReplaceLineEndings("\r\n"));

        var result = await new AiderIntegrator(home).UninstallAsync(ProjectDir, scope, new Dictionary<string, string>(), default);

        result.RemovedFiles.Should().Equal(path);
        File.Exists(path).Should().BeFalse();
    }

    [Theory]
    [InlineData(HookScope.Project, "dtk init aider")]
    [InlineData(HookScope.Global, "dtk init aider --global")]
    internal async Task Uninstall_EditedAiderInstructions_KeptWithANoteOnRemovingThem(HookScope scope, string command)
    {
        var home = Home;
        var path = await WriteAsync(
            scope == HookScope.Global ? home.AiderInstructionsPath : Path.Combine(ProjectDir, ".aider-dtk-instructions.md"),
            V080MarkdownRule + "\n- My own note.\n");

        var result = await new AiderIntegrator(home).UninstallAsync(ProjectDir, scope, new Dictionary<string, string>(), default);

        result.SkippedFiles.Should().Equal(path);
        result.Notes.Should().ContainSingle().Which.Should()
            .StartWith($"{path} was kept")
            .And.EndWith($"run `{command} --force` to restore dtk's version, then `{command} --uninstall`.");
        File.Exists(path).Should().BeTrue();
    }

    private static CursorIntegrator Cursor(string root) => new(
        new RtkHookCoexistence(Path.Combine(root, "no-claude"), Path.Combine(root, "no-rtk.toml")),
        new HomePaths(Path.Combine(root, "no-home")));

    private static async Task<string> WriteAsync(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
        return path;
    }

    private static async Task<string> ReadAsync(string path) =>
        (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n");
}
