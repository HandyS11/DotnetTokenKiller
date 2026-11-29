using System.Reflection;
using DotnetTokenKiller.Cli.Commands;
using DotnetTokenKiller.Domain;
using Spectre.Console.Cli;

namespace DotnetTokenKiller.Cli;

/// <summary>
/// Declares the dtk command tree: command names, descriptions, and usage examples.
/// Extracted from the entry point so the CLI's user-facing help surface is reachable
/// from in-process tests rather than only via an out-of-process binary invocation.
/// </summary>
internal static class CliConfigurator
{
    /// <summary>The <c>dotnet</c> branch name.</summary>
    public const string DotnetCommand = "dotnet";

    /// <summary>The <c>init</c> command name.</summary>
    public const string InitCommand = "init";

    /// <summary>The <c>init</c> command's former name, kept as an alias so existing scripts and docs keep working.</summary>
    public const string IntegrateAlias = "integrate";

    /// <summary>The <c>pipe</c> command name.</summary>
    public const string PipeCommand = "pipe";

    /// <summary>The <c>log</c> command name.</summary>
    public const string LogCommand = "log";

    /// <summary>The <c>config</c> branch name.</summary>
    public const string ConfigBranch = "config";

    /// <summary>The <c>completion</c> command name.</summary>
    public const string CompletionCommand = "completion";

    /// <summary>The <c>init</c> option that installs into the user's global configuration.</summary>
    private const string GlobalOption = "--global";

    /// <summary>Version reported by <c>--version</c>, read from the assembly's informational version.</summary>
    public static string DefaultVersion =>
        typeof(CliConfigurator).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "0.0.0";

    /// <summary>Registers every dtk command, branch, description, and example.</summary>
    /// <param name="config">The Spectre.Console.Cli configurator to populate.</param>
    /// <param name="version">The version string reported by <c>--version</c>.</param>
    public static void Configure(IConfigurator config, string version)
    {
        ArgumentNullException.ThrowIfNull(config);

        config.SetApplicationName("dtk");
        config.SetApplicationVersion(version);
        config.Settings.StrictParsing = false;

        config.AddBranch(DotnetCommand, dotnet =>
        {
            dotnet.SetDescription("Run dotnet commands with filtered output");
            dotnet.AddCommand<DotnetBuildCommand>(DotnetSubcommands.Build)
                .WithDescription("Run dotnet build with filtered output")
                .WithExample(DotnetCommand, DotnetSubcommands.Build, "MyApp.slnx")
                .WithExample(DotnetCommand, DotnetSubcommands.Build, "src/MyApp.csproj", "--no-restore");
            dotnet.AddCommand<DotnetTestCommand>(DotnetSubcommands.Test)
                .WithDescription("Run dotnet test with filtered output")
                .WithExample(DotnetCommand, "test")
                .WithExample(DotnetCommand, "test", "--filter", "Category=Unit");
            dotnet.AddCommand<DotnetRestoreCommand>(DotnetSubcommands.Restore)
                .WithDescription("Run dotnet restore with filtered output")
                .WithExample(DotnetCommand, "restore");
            dotnet.AddCommand<DotnetCleanCommand>(DotnetSubcommands.Clean)
                .WithDescription("Run dotnet clean with filtered output")
                .WithExample(DotnetCommand, "clean");
            dotnet.AddCommand<DotnetFormatCommand>(DotnetSubcommands.Format)
                .WithDescription("Run dotnet format with filtered output")
                .WithExample(DotnetCommand, "format")
                .WithExample(DotnetCommand, "format", "--verify-no-changes");
            dotnet.AddBranch("list", list =>
            {
                list.SetDescription("Run dotnet list commands with filtered output");
                list.AddCommand<DotnetListPackageCommand>("package")
                    .WithDescription("Run dotnet list package with filtered output")
                    .WithExample(DotnetCommand, "list", "package")
                    .WithExample(DotnetCommand, "list", "package", "--outdated");
            });
            dotnet.AddCommand<DotnetPublishCommand>(DotnetSubcommands.Publish)
                .WithDescription("Run dotnet publish with filtered output")
                .WithExample(DotnetCommand, DotnetSubcommands.Publish)
                .WithExample(DotnetCommand, DotnetSubcommands.Publish, "src/MyApp.csproj", "-c", "Release");
            dotnet.AddCommand<DotnetPackCommand>(DotnetSubcommands.Pack)
                .WithDescription("Run dotnet pack with filtered output")
                .WithExample(DotnetCommand, DotnetSubcommands.Pack)
                .WithExample(DotnetCommand, DotnetSubcommands.Pack, "-o", "artifacts");
            dotnet.AddBranch("tool", tool =>
            {
                tool.SetDescription("Run dotnet tool restore with filtered output");
                tool.AddCommand<DotnetToolRestoreCommand>("restore")
                    .WithDescription("Run dotnet tool restore with filtered output")
                    .WithExample(DotnetCommand, "tool", "restore");
            });

            // The tools below own their short options and their help: `dtk dotnet ef migrations --help` prints ef's.
            dotnet.AddBranch("ef", ef =>
            {
                ef.SetDescription("Run dotnet ef migrations and database with filtered output");
                ef.AddCommand<DotnetEfMigrationsCommand>("migrations")
                    .WithDescription("Run dotnet ef migrations with filtered output")
                    .WithExample(DotnetCommand, "ef", "migrations", "add", "Initial");
                ef.AddCommand<DotnetEfDatabaseCommand>("database")
                    .WithDescription("Run dotnet ef database with filtered output")
                    .WithExample(DotnetCommand, "ef", "database", "update");
            });
            dotnet.AddCommand<DotnetStrykerCommand>(DotnetSubcommands.Stryker)
                .WithDescription("Run dotnet stryker with filtered output")
                .WithExample(DotnetCommand, DotnetSubcommands.Stryker);
            dotnet.AddBranch("jb", jb =>
            {
                jb.SetDescription("Run dotnet jb cleanupcode with filtered output");
                jb.AddCommand<DotnetJbCleanupCodeCommand>("cleanupcode")
                    .WithDescription("Run dotnet jb cleanupcode with filtered output")
                    .WithExample(DotnetCommand, "jb", "cleanupcode", "MyApp.slnx");
            });
        });

        config.AddCommand<Commands.PipeCommand>(PipeCommand)
            .WithDescription("Filter output piped in from a command dtk did not run")
            .WithExample(PipeCommand, DotnetSubcommands.Build);

        config.AddCommand<Commands.InitCommand>(InitCommand)
            .WithAlias(IntegrateAlias)
            .WithDescription("Install dtk integration artifacts for an AI assistant provider")
            .WithExample(InitCommand, "claude")
            .WithExample(InitCommand, "claude", "--dir", "/path/to/project", "--force")
            .WithExample(InitCommand, "copilot")
            .WithExample(InitCommand, "copilot-cli")
            .WithExample(InitCommand, "copilot-cli", GlobalOption)
            .WithExample(InitCommand, "gemini")
            .WithProjectAndGlobalExamples("codex", "opencode")
            .WithExample(InitCommand, "pi", GlobalOption)
            .WithProjectAndGlobalExamples("antigravity", "cursor", "devin", "droid", "crush", "kilo", "amp")
            .WithExample(InitCommand, "aider")
            .WithExample(InitCommand, "jetbrains")
            .WithExample(InitCommand, "claude", "--uninstall")
            .WithExample(InitCommand, "codex", GlobalOption, "--uninstall");

        config.AddBranch(ConfigBranch, cfg =>
        {
            cfg.SetDescription("View or modify dtk configuration");
            cfg.SetDefaultCommand<ConfigShowCommand>();
            cfg.AddCommand<ConfigShowCommand>("show")
                .WithDescription("Display the current configuration")
                .WithExample(ConfigBranch, "show");
            cfg.AddCommand<ConfigSetCommand>("set")
                .WithDescription("Set a configuration value")
                .WithExample(ConfigBranch, "set", "tracking.enabled", "false")
                .WithExample(ConfigBranch, "set", "display.emoji", "false")
                .WithExample(ConfigBranch, "set", "tee.mode", "Always");
        });

        config.AddCommand<DoctorCommand>("doctor")
            .WithDescription("Run diagnostics to verify dtk is set up correctly")
            .WithExample("doctor");

        config.AddCommand<Commands.CompletionCommand>(CompletionCommand)
            .WithDescription("Print shell completion script")
            .WithExample(CompletionCommand, "bash")
            .WithExample(CompletionCommand, "zsh")
            .WithExample(CompletionCommand, "fish")
            .WithExample(CompletionCommand, "powershell");

        config.AddCommand<GainCommand>("gain")
            .WithDescription("Show token savings analytics")
            .WithExample("gain")
            .WithExample("gain", "--days", "7")
            .WithExample("gain", "--project")
            .WithExample("gain", "--json");

        config.AddCommand<Commands.LogCommand>(LogCommand)
            .WithDescription("Show the full output of a previous run")
            .WithExample("log")
            .WithExample("log", DotnetSubcommands.Build)
            .WithExample("log", "--list")
            .WithExample("log", "--full")
            .WithExample("log", DotnetSubcommands.Test, "--filtered");

        config.AddCommand<ResetCommand>("reset")
            .WithDescription("Clear all tracking data")
            .WithExample("reset");
    }

    /// <summary>Adds a project and a <c>--global</c> <c>init</c> example for each provider, in order.</summary>
    /// <param name="command">The <c>init</c> command's configurator.</param>
    /// <param name="providers">The providers to add examples for.</param>
    /// <returns>The same configurator, for chaining.</returns>
    private static ICommandConfigurator WithProjectAndGlobalExamples(
        this ICommandConfigurator command, params string[] providers)
    {
        foreach (var provider in providers)
        {
            command.WithExample(InitCommand, provider).WithExample(InitCommand, provider, GlobalOption);
        }

        return command;
    }
}
