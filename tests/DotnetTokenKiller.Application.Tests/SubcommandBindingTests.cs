using DotnetTokenKiller.Application.Filters;
using DotnetTokenKiller.Application.Integration;
using DotnetTokenKiller.Application.Integration.Hooks;
using DotnetTokenKiller.Domain;
using DotnetTokenKiller.Domain.Files;
using DotnetTokenKiller.Domain.Filters;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DotnetTokenKiller.Application.Tests;

/// <summary>
/// Binds the Application layer's restatements of the supported subcommands back to
/// <see cref="DotnetSubcommands"/>, and locks this repo's own committed hook to the generated
/// template. These are the seams generation cannot close: a registration that is simply absent,
/// or a committed file that drifts from what would now be generated, produces no compile error
/// and no runtime error until a user hits it.
/// </summary>
public sealed class SubcommandBindingTests
{
    [Fact]
    public void EverySubcommand_ResolvesAKeyedOutputFilter()
    {
        var provider = new ServiceCollection().AddApplication().BuildServiceProvider();

        foreach (var subcommand in DotnetSubcommands.Ordered)
        {
            var filter = provider.GetKeyedService<IOutputFilter>(subcommand);

            filter.Should().NotBeNull(
                "'{0}' is a canonical subcommand, so AddApplication must register a filter keyed to it",
                subcommand);
        }
    }

    [Fact]
    public void NotRefilterableFromLog_NamesExactlyTheFiltersThatNeedMoreThanTheirOutput()
    {
        var provider = new ServiceCollection().AddApplication().BuildServiceProvider();

        var needMore = DotnetSubcommands.Ordered.Where(subcommand =>
        {
            var type = provider.GetRequiredKeyedService<IOutputFilter>(subcommand).GetType();
            return typeof(ISnapshotFilter).IsAssignableFrom(type)
                   || type.GetConstructors().Any(constructor => constructor.GetParameters()
                       .Any(parameter => parameter.ParameterType == typeof(IArtifactFileReader)));
        });

        DotnetSubcommands.NotRefilterableFromLog.Should().BeEquivalentTo(needMore);
    }

    [Fact]
    public void NoFilter_IsRegisteredUnderANonCanonicalKey()
    {
        var services = new ServiceCollection().AddApplication();

        var keys = services
            .Where(descriptor => descriptor.ServiceType == typeof(IOutputFilter))
            .Select(descriptor => descriptor.ServiceKey)
            .OfType<string>();

        keys.Should().BeEquivalentTo(
            DotnetSubcommands.Ordered,
            "a filter registered under a typo'd or orphaned key would resolve for no dtk-handled subcommand "
            + "while still silently satisfying container validation");
    }

    [Fact]
    public void EfMigrationsAndEfDatabase_ResolveTheSameFilter()
    {
        // One filter reads both: `database update` is the usual companion of `migrations add`, with the same noise.
        var provider = new ServiceCollection().AddApplication().BuildServiceProvider();

        provider.GetRequiredKeyedService<IOutputFilter>(FilterKeys.EfMigrations).Should().BeOfType<DotnetEfFilter>();
        provider.GetRequiredKeyedService<IOutputFilter>(FilterKeys.EfDatabase).Should().BeOfType<DotnetEfFilter>();
    }

    [Fact]
    public void HookRewrite_CoversExactlyTheCanonicalSubcommands()
    {
        // Pinned to literals rather than derived from DotnetSubcommands.Ordered, so a subcommand added there
        // must be added here too — and this test proves the hook rewrites it.
        string[] expected =
        [
            "build", "test", "restore", "clean", "format", "list package", "publish", "pack", "tool restore",
            "ef migrations", "ef database", "stryker", "jb cleanupcode"
        ];

        DotnetSubcommands.Ordered.Should().Equal(expected);
        foreach (var sub in expected)
        {
            DotnetCommandRewriter.Rewrite($"dotnet {sub}").Should().Be($"dtk dotnet {sub}");
        }
    }

    [Fact]
    public void RepoCopilotInstructions_MatchesTheGeneratedSection()
    {
        var repoRoot = FindRepoRoot();
        var instructionsPath = Path.Combine(repoRoot, ".github", "copilot-instructions.md");

        File.Exists(instructionsPath).Should().BeTrue(
            "this repo ships its own copy of the Copilot CLI instructions at {0}", instructionsPath);

        var committed = File.ReadAllText(instructionsPath);

        // Nothing else binds this file to its generator, so a subcommand addition can leave it
        // stale silently — the exact failure this test exists to prevent. The committed file
        // predates section-merging and happens to be nothing but the dtk-managed section, so it
        // must be byte-identical to CopilotCliIntegrator.CopilotSection; a repo that also carried
        // hand-written content outside the '<!-- dtk -->' / '<!-- /dtk -->' markers would need a
        // substring assertion instead.
        committed.Should().Be(
            CopilotCliIntegrator.CopilotSection,
            "the committed instructions must be regenerated (via 'dtk init copilot-cli' into a "
            + "scratch directory, then copied over) whenever the template changes, or this repo's own "
            + "copilot-instructions.md silently stops advertising the newest subcommand");
    }

    [Fact]
    public void IntegrationProse_ListsEveryCanonicalSubcommand()
    {
        // Pinned literals, for the same reason as the hook assertions above: deriving these from
        // DotnetSubcommands.Ordered would make the expectation move in lockstep with the source, and
        // the test could never fail. Adding a subcommand means editing these by hand.
        const string expectedProse =
            "build, test, restore, clean, format, list package, publish, pack, tool restore, ef migrations, "
            + "ef database, stryker, and jb cleanupcode";
        const string expectedAlternation =
            "build|test|restore|clean|format|list package|publish|pack|tool restore|ef migrations|ef database|"
            + "stryker|jb cleanupcode";
        const string expectedSlashAlternation =
            "build/test/restore/clean/format/list package/publish/pack/tool restore/ef migrations/ef database/"
            + "stryker/jb cleanupcode";
        const string expectedBacktickProse =
            "`dotnet build`, `test`, `restore`, `clean`, `format`, `list package`, `publish`, `pack`, `tool restore`, "
            + "`ef migrations`, `ef database`, `stryker`, and `jb cleanupcode`";

        IntegrationInstructions.SubcommandProse.Should().Be(
            expectedProse,
            "the shared instructions must name every dtk-handled subcommand, or users are told to "
            + "keep using raw dotnet for the newest one");
        IntegrationInstructions.SubcommandAlternation.Should().Be(expectedAlternation);
        IntegrationInstructions.SubcommandSlashAlternation.Should().Be(
            expectedSlashAlternation,
            "the Aider conf-section comment must name every dtk-handled subcommand, or a user "
            + "reading .aider.conf.yml would not know dtk covers the newest one");
        IntegrationInstructions.SubcommandBacktickProse.Should().Be(
            expectedBacktickProse,
            "the Claude Code skill's 'Drop-in replacement for' sentence must name every dtk-handled "
            + "subcommand, or a user reading the skill would not know dtk covers the newest one");
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "one")]
    [InlineData(2, "one and two")]
    [InlineData(3, "one, two, and three")]
    [InlineData(4, "one, two, three, and four")]
    public void BuildProse_UsesTheSerialCommaOnlyForThreeOrMoreNames(int count, string expected)
    {
        // The two-name case is unreachable while Ordered holds more than two, but the prose it
        // produces is user-facing, so the join is verified across every arm rather than only the
        // arm today's canonical list happens to take.
        string[] names = ["one", "two", "three", "four"];

        IntegrationInstructions.BuildProse(names[..count]).Should().Be(expected);
    }

    [Fact]
    public void Skill_Description_NamesTheOptionsBeyondPlainUse()
    {
        // Pinned to the literal bytes: the description is the skill's trigger, and since the agent rules reach every
        // agent at its start, it triggers on what they leave out rather than on every dotnet command. A single-quoted
        // YAML value, so it holds no apostrophe.
        const string expectedDescription =
            "Reference for DotnetTokenKiller (dtk) options beyond plain use: keeping the raw output of a run (--tee), "
            + "the console output of a failing test (--show-output), the tests that passed (--names), failing a run that "
            + "matched no test (--fail-on-empty), capping output (--max-lines), the saved raw output of a run (dtk log), "
            + "filtering saved output (dtk pipe), every warning of a build, and token savings (dtk gain).";

        SharedInstructionArtifacts.SkillMarkdown.Should().Contain($"description: '{expectedDescription}'\n");
        expectedDescription.Should().NotContain("'");
    }

    [Fact]
    public void ClaudeSkill_EmbedsTheSharedPassthroughAndRawOutputNotes()
    {
        // The skill restates nothing the shared instructions say: it embeds their passthrough and raw-output notes, so
        // the two cannot drift, and leaves their examples and the agent rules to the instructions and the context.
        SharedInstructionArtifacts.SkillMarkdown.Should()
            .Contain(IntegrationInstructions.PassthroughBullets)
            .And.Contain(IntegrationInstructions.RawOutputBullet)
            .And.NotContain("dtk dotnet build MyProject.slnx");
        IntegrationInstructions.UsageBody.Should()
            .Contain(IntegrationInstructions.PassthroughBullets)
            .And.Contain(IntegrationInstructions.OptionBullets)
            .And.EndWith(IntegrationInstructions.RawOutputBullet);
    }

    [Fact]
    public void SharedInstructions_MentionEverySubcommandInTheIntro()
    {
        foreach (var subcommand in DotnetSubcommands.Ordered)
        {
            IntegrationInstructions.Intro.Should().Contain(
                subcommand,
                "'{0}' is canonical, so the instructions embedded by every provider must mention it",
                subcommand);
        }
    }

    /// <summary>
    /// Walks up from the test assembly to the directory holding <c>DotnetTokenKiller.slnx</c>.
    /// xunit 2.x has no runtime skip, and the test project only ever runs from inside the repo,
    /// so not finding it is a failure rather than a skip.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// No ancestor of <see cref="AppContext.BaseDirectory"/> contains <c>DotnetTokenKiller.slnx</c>.
    /// </exception>
    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DotnetTokenKiller.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException(
            $"Could not locate DotnetTokenKiller.slnx above {AppContext.BaseDirectory}.");
    }
}
