using DotnetTokenKiller.Application.Helpers;
using DotnetTokenKiller.Application.UseCases;
using DotnetTokenKiller.Domain.Configuration;
using DotnetTokenKiller.Domain.Filters;
using DotnetTokenKiller.Domain.Tee;
using DotnetTokenKiller.Domain.Tracking;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace DotnetTokenKiller.Application.Tests.UseCases;

[Collection(NoColorEnvironment.Name)]
public sealed class LogRefilterUseCaseTests : IDisposable
{
    private static readonly SavedCommand TestCommand = new("test", ["tests/App.Tests", "--no-build"]);

    private readonly IConfigProvider _configProvider = Substitute.For<IConfigProvider>();
    private readonly StringWriter _output = new();
    private readonly ITracker _tracker = Substitute.For<ITracker>();

    public LogRefilterUseCaseTests() =>
        _configProvider.LoadAsync(Arg.Any<CancellationToken>()).Returns(DtkConfig.Default);

    public void Dispose() => _output.Dispose();

    private LogRefilterUseCase Create() =>
        new(new FilteredOutputPipeline(_tracker, _output, _configProvider));

    private static LogView View(
        string body,
        int? exitCode = 1,
        RunSource source = RunSource.Run,
        string cwd = "/proj")
    {
        var header = new TeeLogHeader("dotnet test tests/App.Tests --no-build", cwd, exitCode, source,
            DateTimeOffset.UtcNow);
        var entry = new TeeLogEntry("/logs/x.log", header, body.Length, DateTimeOffset.UtcNow, "test");
        return new LogView(entry, body, 1, 1);
    }

    private sealed class RecordingFilter(string output = "filtered\n✗ dotnet test: failed\n") : IContextualOutputFilter
    {
        public string? ReceivedOutput { get; private set; }

        public int? ReceivedExitCode { get; private set; }

        public FilterContext? ReceivedContext { get; private set; }

        public string Apply(string strippedOutput, int exitCode) =>
            Apply(strippedOutput, exitCode, FilterContext.Unknown).Output;

        public FilterResult Apply(string strippedOutput, int exitCode, FilterContext context)
        {
            ReceivedOutput = strippedOutput;
            ReceivedExitCode = exitCode;
            ReceivedContext = context;
            return new FilterResult(output);
        }
    }

    [Fact]
    public async Task RunAsync_FiltersTheSavedBodyWithTheSavedExitCode_AndReturnsZero()
    {
        var filter = new RecordingFilter();

        var result = await Create().RunAsync(filter, TestCommand, View("line 1\nline 2"), new OutputOptions(),
            TestOptions.None);

        result.Should().Be(0);
        filter.ReceivedOutput.Should().Be("line 1\nline 2\n");
        filter.ReceivedExitCode.Should().Be(1);
    }

    [Fact]
    public async Task RunAsync_RecordsAPipeSourceRunUnderTheSubcommand()
    {
        await Create().RunAsync(new RecordingFilter(), TestCommand, View("x"), new OutputOptions(),
            TestOptions.None);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.Source == RunSource.Pipe && r.Command == "test" && !r.Success),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_GivesTheFilterTheSavedContext()
    {
        var filter = new RecordingFilter();
        var test = new TestOptions(Names: true);

        await Create().RunAsync(filter, TestCommand, View("x"), new OutputOptions(MaxLines: 6), test);

        var context = filter.ReceivedContext!;
        context.Source.Should().Be(RunSource.Pipe);
        context.Arguments.Should().Equal("tests/App.Tests", "--no-build");
        context.WorkingDirectory.Should().Be("/proj");
        context.Test.Should().Be(test);
        context.MaxLines.Should().Be(6);
        context.ExitCodeGiven.Should().BeTrue();
        context.Changes.Should().BeNull();
        context.WorkTreeChanges.Should().BeNull();
    }

    [Theory]
    [InlineData(RunSource.Pipe, 0, false)]
    [InlineData(RunSource.Pipe, 1, true)]
    [InlineData(RunSource.Run, 0, true)]
    public async Task RunAsync_PipeLogWithZeroExit_LeavesTheExitCodeNotGiven(
        RunSource source, int exitCode, bool expected)
    {
        var filter = new RecordingFilter();

        await Create().RunAsync(filter, TestCommand, View("x", exitCode, source), new OutputOptions(),
            TestOptions.None);

        filter.ReceivedContext!.ExitCodeGiven.Should().Be(expected);
        filter.ReceivedExitCode.Should().Be(exitCode);
    }

    [Fact]
    public async Task RunAsync_TruncatedLog_DropsTheMarkerAndSaysSo()
    {
        var filter = new RecordingFilter();
        var body = "a\nb\n" + TeeTruncationMarker.Render(1048576);

        await Create().RunAsync(filter, TestCommand, View(body), new OutputOptions(), TestOptions.None);

        filter.ReceivedOutput.Should().Be("a\nb\n");
        var lines = _output.ToString().TrimEnd('\n').Split('\n');
        lines[^2].Should().Be("⚠ log truncated at its byte cap: filtered as far as it goes");
    }

    [Fact]
    public async Task RunAsync_HeaderDirectoryNoLongerExists_StillFilters()
    {
        var gone = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing");

        var act = () => Create().RunAsync(new RecordingFilter(), TestCommand, View("x", cwd: gone),
            new OutputOptions(), TestOptions.None);

        await act.Should().NotThrowAsync();
        _output.ToString().Should().NotBeEmpty();
    }

    [Fact]
    public async Task RunAsync_HeaderWithoutAnExitCode_Throws()
    {
        var act = () => Create().RunAsync(new RecordingFilter(), TestCommand, View("x", exitCode: null),
            new OutputOptions(), TestOptions.None);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task RunAsync_LogWithoutAHeader_Throws()
    {
        var entry = new TeeLogEntry("/logs/x.log", null, 1, DateTimeOffset.UtcNow, "test");
        var view = new LogView(entry, "x", 1, 1);

        var act = () => Create().RunAsync(new RecordingFilter(), TestCommand, view, new OutputOptions(),
            TestOptions.None);

        await act.Should().ThrowAsync<ArgumentException>();
    }
}
