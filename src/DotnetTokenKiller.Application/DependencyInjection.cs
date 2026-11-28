using System.Text;
using DotnetTokenKiller.Application.Filters;
using DotnetTokenKiller.Application.Integration;
using DotnetTokenKiller.Application.UseCases;
using DotnetTokenKiller.Domain.Files;
using DotnetTokenKiller.Domain.Filters;
using DotnetTokenKiller.Domain.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace DotnetTokenKiller.Application;

/// <summary>DI registration for Application layer services.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers use-cases and filters.</summary>
    /// <param name="services">The service collection to add registrations to.</param>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddTransient<FilteredOutputPipeline>();
        services.AddTransient<FilteredRunUseCase>();
        services.AddTransient<PipeFilterUseCase>();
        services.AddTransient<LogRefilterUseCase>();
        services.AddTransient<GainReportUseCase>();
        services.AddTransient<ResetTrackingUseCase>();
        services.AddTransient<FullResetUseCase>();
        services.AddTransient<ConfigSetUseCase>();
        services.AddTransient<DoctorUseCase>();
        services.AddTransient<HookHealthChecker>();
        services.AddTransient<LogViewUseCase>();
        services.AddKeyedTransient<IOutputFilter, DotnetBuildFilter>(FilterKeys.Build);
        services.AddKeyedTransient<IOutputFilter, DotnetTestFilter>(FilterKeys.Test);
        services.AddKeyedTransient<IOutputFilter, DotnetRestoreFilter>(FilterKeys.Restore);
        services.AddKeyedTransient<IOutputFilter, DotnetCleanFilter>(FilterKeys.Clean);
        services.AddKeyedTransient<IOutputFilter, DotnetFormatFilter>(FilterKeys.Format);
        services.AddKeyedTransient<IOutputFilter, DotnetListPackageFilter>(FilterKeys.ListPackage);
        services.AddKeyedTransient<IOutputFilter, DotnetPublishFilter>(FilterKeys.Publish);
        services.AddKeyedTransient<IOutputFilter, DotnetPackFilter>(FilterKeys.Pack);
        services.AddKeyedTransient<IOutputFilter, DotnetToolRestoreFilter>(FilterKeys.ToolRestore);
        services.AddKeyedTransient<IOutputFilter, DotnetEfFilter>(FilterKeys.EfMigrations);
        services.AddKeyedTransient<IOutputFilter, DotnetEfFilter>(FilterKeys.EfDatabase);
        services.AddKeyedTransient<IOutputFilter>(FilterKeys.Stryker,
            (sp, _) => new DotnetStrykerFilter(sp.GetService<IArtifactFileReader>()));
        services.AddKeyedTransient<IOutputFilter, DotnetJbCleanupCodeFilter>(FilterKeys.JbCleanupCode);
        services.AddSingleton<TextWriter>(_ => Console.Out);

        // Decode piped stdin as UTF-8 explicitly rather than inheriting the OS console code page
        // (Console.In does, via Console.InputEncoding). Without this, non-ASCII bytes garble on
        // platforms whose console code page isn't UTF-8 by default (e.g. windows-latest in CI).
        services.AddSingleton<TextReader>(_ => new StreamReader(
            Console.OpenStandardInput(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true));

        services.AddTransient<RtkHookCoexistence>();
        services.AddSingleton<HomePaths>();
        services.AddTransient<IProviderIntegrator, ClaudeCodeIntegrator>();
        services.AddTransient<IProviderIntegrator, GitHubCopilotIntegrator>();
        services.AddTransient<IProviderIntegrator, CopilotCliIntegrator>();
        services.AddTransient<IProviderIntegrator, GeminiCliIntegrator>();
        services.AddTransient<IProviderIntegrator, CodexIntegrator>();
        services.AddTransient<IProviderIntegrator, OpenCodeIntegrator>();
        services.AddTransient<IProviderIntegrator, PiIntegrator>();
        services.AddTransient<IProviderIntegrator, OhMyPiIntegrator>();
        services.AddTransient<IProviderIntegrator, AntigravityIntegrator>();
        services.AddTransient<IProviderIntegrator, CursorIntegrator>();
        services.AddTransient<IProviderIntegrator, DevinIntegrator>();
        services.AddTransient<IProviderIntegrator, FactoryDroidIntegrator>();
        services.AddTransient<IProviderIntegrator, CrushIntegrator>();
        services.AddTransient<IProviderIntegrator, KiloIntegrator>();
        services.AddTransient<IProviderIntegrator, AmpIntegrator>();
        services.AddTransient<IProviderIntegrator, AiderIntegrator>();
        services.AddTransient<IProviderIntegrator, JetBrainsAiIntegrator>();
        services.AddTransient<IntegrateUseCase>();

        return services;
    }
}
