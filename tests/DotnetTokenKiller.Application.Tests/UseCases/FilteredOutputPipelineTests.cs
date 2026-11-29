using System.Diagnostics;
using DotnetTokenKiller.Application.Helpers;
using DotnetTokenKiller.Application.UseCases;
using DotnetTokenKiller.Domain.Configuration;
using DotnetTokenKiller.Domain.Filters;
using DotnetTokenKiller.Domain.Tee;
using DotnetTokenKiller.Domain.Tracking;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace DotnetTokenKiller.Application.Tests.UseCases;

[Collection(NoColorEnvironment.Name)]
public class FilteredOutputPipelineTests
{
    private readonly IConfigProvider _configProvider = Substitute.For<IConfigProvider>();
    private readonly IOutputFilter _filter = Substitute.For<IOutputFilter>();
    private readonly FilteredOutputPipeline _sut;
    private readonly ITracker _tracker = Substitute.For<ITracker>();

    public FilteredOutputPipelineTests()
    {
        _configProvider.LoadAsync(Arg.Any<CancellationToken>()).Returns(DtkConfig.Default);
        _sut = new FilteredOutputPipeline(_tracker, TextWriter.Null, _configProvider);
    }

    private FilteredOutputRequest Request(
        string raw = "raw output",
        int exitCode = 0,
        RunSource source = RunSource.Run,
        string command = "dotnet build",
        OutputOptions? options = null) =>
        new(_filter, raw, exitCode, command["dotnet ".Length..], command, source,
            options ?? new OutputOptions(), Stopwatch.GetTimestamp());

    private static ITeeSession SessionWithHint(string hint)
    {
        var session = Substitute.For<ITeeSession>();
        session.Writer.Returns(TextWriter.Null);
        session.FinalizeAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(hint);
        return session;
    }

    private sealed class FakeContextualFilter(FilterResult result) : IContextualOutputFilter
    {
        public FilterContext? ReceivedContext { get; private set; }

        public int? ReceivedExitCode { get; private set; }

        public string Apply(string strippedOutput, int exitCode) =>
            Apply(strippedOutput, exitCode, FilterContext.Unknown).Output;

        public FilterResult Apply(string strippedOutput, int exitCode, FilterContext context)
        {
            ReceivedContext = context;
            ReceivedExitCode = exitCode;
            return result;
        }
    }

    private static FilteredOutputRequest ContextualRequest(IOutputFilter filter, TestOptions test, int exitCode = 0) =>
        new(filter, "raw output", exitCode, "test", "dotnet test", RunSource.Run, new OutputOptions(),
            Stopwatch.GetTimestamp())
        {
            Context = new FilterContext { Arguments = ["--filter", "X"], Test = test }
        };

    [Fact]
    public async Task ProcessAsync_PassesContextToContextualFilter()
    {
        var filter = new FakeContextualFilter(new FilterResult("ok"));

        await _sut.ProcessAsync(ContextualRequest(filter, TestOptions.None), NullTeeSession.Instance);

        filter.ReceivedContext!.Arguments.Should().Equal("--filter", "X");
    }

    [Fact]
    public async Task ProcessAsync_PassesTheCapToAContextualFilter()
    {
        var capped = new FakeContextualFilter(new FilterResult("ok"));
        var uncapped = new FakeContextualFilter(new FilterResult("ok"));

        await _sut.ProcessAsync(
            ContextualRequest(capped, TestOptions.None) with { Options = new OutputOptions(MaxLines: 6) },
            NullTeeSession.Instance);
        await _sut.ProcessAsync(ContextualRequest(uncapped, TestOptions.None), NullTeeSession.Instance);

        capped.ReceivedContext!.MaxLines.Should().Be(6);
        capped.ReceivedContext.Arguments.Should().Equal("--filter", "X");
        uncapped.ReceivedContext!.MaxLines.Should().Be(0);
    }

    [Fact]
    public async Task ProcessAsync_ReturnsNoTestsMatchedExitCode_WhenFailOnEmptyAndVerdictEmpty()
    {
        var filter = new FakeContextualFilter(new FilterResult("no tests", NoTestsMatched: true));
        var session = SessionWithHint("hint");

        var exitCode = await _sut.ProcessAsync(
            ContextualRequest(filter, new TestOptions(FailOnEmpty: true)), session);

        exitCode.Should().Be(8);
        filter.ReceivedExitCode.Should().Be(0);
        await session.Received(1).FinalizeAsync(8, Arg.Any<CancellationToken>());
        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => !r.Success), Arg.Any<CancellationToken>());
    }

    [Theory]
    // The filter recognised nothing (the raw-tail fallback) or threw: either way dtk could not read the output, so
    // --fail-on-empty cannot confirm that a test ran and fails closed.
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessAsync_FailOnEmpty_FailsClosed_WhenTheOutputCannotBeRead(bool filterThrows)
    {
        var filter = Substitute.For<IContextualOutputFilter>();
        if (filterThrows)
        {
            filter.Apply(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<FilterContext>())
                .Throws(new InvalidOperationException("boom"));
        }
        else
        {
            filter.Apply(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<FilterContext>())
                .Returns(new FilterResult(string.Empty));
        }

        var session = SessionWithHint("hint");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = ContextualRequest(filter, new TestOptions(FailOnEmpty: true)) with { RawOutput = "a\nb\n" };

        var exitCode = await sut.ProcessAsync(request, session);

        exitCode.Should().Be(8);
        writer.ToString().Should().Be(
            "a\nb\n✗ dotnet test: output not recognized — --fail-on-empty could not confirm a test ran\n");
        await session.Received(1).FinalizeAsync(8, Arg.Any<CancellationToken>());
        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => !r.Success), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_FailOnEmpty_FailsClosed_WhenThereIsNoOutput()
    {
        var filter = new FakeContextualFilter(new FilterResult(string.Empty));
        var session = SessionWithHint("hint");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = ContextualRequest(filter, new TestOptions(FailOnEmpty: true)) with { RawOutput = "" };

        var exitCode = await sut.ProcessAsync(request, session);

        exitCode.Should().Be(8);
        writer.ToString().Should().Be("✗ dotnet test: no output — --fail-on-empty could not confirm a test ran\n");
        await session.Received(1).FinalizeAsync(8, Arg.Any<CancellationToken>());
        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => !r.Success), Arg.Any<CancellationToken>());
    }

    [Theory]
    // Without the flag nothing changes; with it, a failed run keeps the child's own code and status line.
    [InlineData(false, 0, 0, "a\n⚠ dotnet test: output not recognized, raw tail shown above\n")]
    [InlineData(true, 1, 1, "a\n✗ dotnet test failed (exit 1)\n")]
    [InlineData(false, 1, 1, "a\n✗ dotnet test failed (exit 1)\n")]
    public async Task ProcessAsync_RawTailFallback_KeepsTheChildsVerdict_UnlessFailOnEmptyMeetsAZeroExit(
        bool failOnEmpty, int childExitCode, int expectedExitCode, string expectedOutput)
    {
        var filter = new FakeContextualFilter(new FilterResult(string.Empty));
        var session = SessionWithHint("hint");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var test = new TestOptions(FailOnEmpty: failOnEmpty);
        var request = ContextualRequest(filter, test, childExitCode) with { RawOutput = "a\n" };

        var exitCode = await sut.ProcessAsync(request, session);

        exitCode.Should().Be(expectedExitCode);
        writer.ToString().Should().Be(expectedOutput);
        await session.Received(1).FinalizeAsync(expectedExitCode, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("a\n", 1, false, "a\n✗ dotnet jb cleanupcode failed (exit 1)\n")]
    [InlineData("a\n", 0, false, "a\n⚠ dotnet jb cleanupcode: output not recognized, raw tail shown above\n")]
    [InlineData("", 0, false, "✓ dotnet jb cleanupcode (no output)\n")]
    [InlineData("a\n", 1, true, "a\n✗ dotnet jb cleanupcode failed (exit 1)\n")]
    public async Task ProcessAsync_Fallback_NamesTheSubcommandWithoutItsArguments(
        string raw, int exitCode, bool faulted, string expected)
    {
        var filter = Substitute.For<IOutputFilter>();
        if (faulted)
        {
            filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Throws(new InvalidOperationException("boom"));
        }
        else
        {
            filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns(string.Empty);
        }

        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = new FilteredOutputRequest(
            filter, raw, exitCode, "jb cleanupcode",
            "dotnet jb cleanupcode App.slnx --profile=P --include=src/a/b.cs --no-build",
            RunSource.Run, new OutputOptions(), Stopwatch.GetTimestamp());

        await sut.ProcessAsync(request, NullTeeSession.Instance);

        writer.ToString().Should().Be(expected);
    }

    [Fact]
    public async Task ProcessAsync_KeepsChildExitCode_WhenVerdictEmptyWithoutFailOnEmpty()
    {
        var filter = new FakeContextualFilter(new FilterResult("no tests", NoTestsMatched: true));
        var session = SessionWithHint("hint");

        var exitCode = await _sut.ProcessAsync(ContextualRequest(filter, TestOptions.None), session);

        exitCode.Should().Be(0);
        await session.Received(1).FinalizeAsync(0, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_ReturnsSuppliedExitCode()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");

        var exitCode = await _sut.ProcessAsync(Request(exitCode: 42), NullTeeSession.Instance);

        exitCode.Should().Be(42);
    }

    [Fact]
    public async Task ProcessAsync_StripsAnsiBeforePassingToTheFilter()
    {
        // The pipeline is the sole owner of ANSI stripping: every IOutputFilter.Apply implementation
        // assumes its input has already been stripped and does not strip again. This pins that
        // contract at the seam between the two, independent of any single filter's own behavior.
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");

        await _sut.ProcessAsync(Request(raw: "\x1b[32mBuild succeeded.\x1b[0m\n"), NullTeeSession.Instance);

        _filter.Received(1).Apply(Arg.Is<string>(s => !s.Contains('\x1b')), Arg.Any<int>());
    }

    [Fact]
    public async Task ProcessAsync_RecordsSuppliedSource()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");

        await _sut.ProcessAsync(Request(source: RunSource.Pipe), NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.Source == RunSource.Pipe && r.Command == "build"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_FilterThrows_RecordsFilterFaulted()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Throws(new InvalidOperationException("boom"));

        await _sut.ProcessAsync(Request(), NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.Outcome == RunOutcome.FilterFaulted),
            Arg.Any<CancellationToken>());
    }

    private const string TenLines = "l1\nl2\nl3\nl4\nl5\nl6\nl7\nl8\nl9\nl10\n";

    [Fact]
    public async Task ProcessAsync_NoCap_RecordsTheRawTokensAsTheBaseline()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");

        await _sut.ProcessAsync(Request(), NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.InputTokens > 0 && r.BaselineTokens == r.InputTokens),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_NoCap_LargeRaw_ClampsTheBaselineAtTheReaderLimit()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");
        var raw = string.Concat(Enumerable.Repeat(
            "App.cs(1,1): error CS0029: Cannot convert type 'string' to 'int'\n", 2000));

        await _sut.ProcessAsync(Request(raw: raw), NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.InputTokens > 8000 && r.BaselineTokens == 8000),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_MaxLines_LargeTail_ClampsTheBaselineAtTheReaderLimit()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered\n✓ ok\n");
        var raw = string.Concat(Enumerable.Repeat(
            "App.cs(1,1): error CS0029: Cannot convert type 'string' to 'int'\n", 2000));

        await _sut.ProcessAsync(Request(raw: raw, options: new OutputOptions(MaxLines: 1500)),
            NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.InputTokens > 8000 && r.BaselineTokens == 8000),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_MaxLines_RecordsTheTokensOfTheRawTail()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered\n✓ ok\n");
        var expected = TokenEstimator.Estimate("l8\nl9\nl10\n");

        await _sut.ProcessAsync(Request(raw: TenLines, options: new OutputOptions(MaxLines: 3)),
            NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.BaselineTokens == expected), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_MaxLines_LargerThanTheOutput_BaselineIsTheWholeRaw()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered\n✓ ok\n");

        await _sut.ProcessAsync(Request(raw: TenLines, options: new OutputOptions(MaxLines: 50)),
            NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.BaselineTokens == r.InputTokens), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_Baseline_NeverExceedsTheRawTokens()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered\n✓ ok\n");
        var counter = new ChunkedTokenCounter(TokenizerModel.Cl100kBase, ChunkedTokenCounter.DefaultMinChunkChars,
            static (_, _) => 1);
        counter.Append(TenLines);
        counter.Finish(string.Empty);
        var request = Request(raw: TenLines, options: new OutputOptions(MaxLines: 5)) with
        {
            InputTokenCounter = counter
        };
        var tailTokens = TokenEstimator.Estimate("l6\nl7\nl8\nl9\nl10\n");

        await _sut.ProcessAsync(request, NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.BaselineTokens == r.InputTokens && r.InputTokens < tailTokens),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_EmptyRaw_RecordsZeroBaseline()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("✓ dotnet format (nothing to format)\n");

        await _sut.ProcessAsync(Request(raw: "", options: new OutputOptions(MaxLines: 6)), NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.BaselineTokens == 0), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_RawTailFallback_RecordsTheBaselineByTheSameRule()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("");
        var expected = TokenEstimator.Estimate("b\nc\n");

        await _sut.ProcessAsync(Request(raw: "a\nb\nc\n", exitCode: 1, options: new OutputOptions(MaxLines: 2)),
            NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.Outcome == RunOutcome.RawTailFallback && r.BaselineTokens == expected),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_EmptyFilterOutputOnFailure_RecordsRawTailFallback()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("");

        await _sut.ProcessAsync(Request(exitCode: 1), NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.Outcome == RunOutcome.RawTailFallback),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_EmptyFilterOutputOnSuccess_WritesRawTailThenWarningLast()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);

        await sut.ProcessAsync(Request(raw: "a\nb\n", command: "dotnet test"), NullTeeSession.Instance);

        writer.ToString().Should().Be("a\nb\n⚠ dotnet test: output not recognized, raw tail shown above\n");
    }

    [Fact]
    public async Task ProcessAsync_EmptyFilterOutputOnSuccess_RecordsRawTailFallback()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns(" \n");

        await _sut.ProcessAsync(Request(raw: "a\n"), NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.Outcome == RunOutcome.RawTailFallback && r.Success),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_RawTailFallbackOnFailure_EndsWithStatusLine()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var raw = string.Join('\n', Enumerable.Range(0, 60).Select(i => $"line {i}")) + "\n";

        await sut.ProcessAsync(Request(raw: raw, exitCode: 1), NullTeeSession.Instance);

        var text = writer.ToString();
        text.Should().EndWith("\n");
        var lines = text.TrimEnd('\n').Split('\n');
        lines.Should().HaveCount(41);
        lines[0].Should().Be("line 20");
        lines[^1].Should().Be("✗ dotnet build failed (exit 1)");
    }

    [Fact]
    public async Task ProcessAsync_RawTailFallbackWithLogHint_PutsTheHintBetweenTailAndStatusLine()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(raw: "a\nb\n", exitCode: 1, options: new OutputOptions(ShowLogHint: true));

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Be("a\nb\n[full output: /x.log]\n✗ dotnet build failed (exit 1)\n");
    }

    private static string NumberedLines(int count) =>
        string.Concat(Enumerable.Range(1, count).Select(i => $"line {i}\n"));

    [Fact]
    public async Task ProcessAsync_MaxLines_CapsFallbackTail_HintStaysBeforeStatus()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(raw: NumberedLines(100), exitCode: 1,
            options: new OutputOptions(ShowLogHint: true, MaxLines: 5));

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Be(
            "line 61\nline 62\nline 63\nline 64\nline 65\n… 35 more lines (dtk log)\n"
            + "[full output: /x.log]\n✗ dotnet build failed (exit 1)\n");
    }

    [Fact]
    public async Task ProcessAsync_MaxLines_FooterSaysRerun_WhenNoLog()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(raw: NumberedLines(100), exitCode: 1, options: new OutputOptions(MaxLines: 5));

        await sut.ProcessAsync(request, NullTeeSession.Instance);

        var lines = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines[^2].Should().Be("… 35 more lines (rerun without --max-lines)");
        lines[^1].Should().Be("✗ dotnet build failed (exit 1)");
    }

    [Fact]
    public async Task ProcessAsync_MaxLines_CapsFaultedFilterRawOutput()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Throws(new InvalidOperationException("boom"));
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(raw: NumberedLines(100), exitCode: 1, options: new OutputOptions(MaxLines: 10));

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        var lines = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines.Should().HaveCount(12);
        lines[10].Should().Be("… 90 more lines (dtk log)");
        lines[^1].Should().Be("✗ dotnet build failed (exit 1)");
    }

    [Fact]
    public async Task ProcessAsync_RawCopyFailure_PrintsWarningBeforeStatus()
    {
        // Pinned order: body, cap footer, --tee warning, log hint, status. The warning is added after
        // capping, so it is never counted or cut, and the status line stays last.
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>())
            .Returns(NumberedLines(10) + "✗ dotnet build: 1 error\n");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(exitCode: 1,
            options: new OutputOptions(ShowLogHint: true, TeePath: "out/raw.log", MaxLines: 3)) with
        {
            RawCopyFailure = "No space left on device"
        };

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Be(
            "line 1\nline 2\nline 3\n… 7 more lines (dtk log build --filtered)\n"
            + "⚠ --tee: could not write out/raw.log: No space left on device\n"
            + "[full output: /x.log]\n✗ dotnet build: 1 error\n");
    }

    [Fact]
    public async Task ProcessAsync_MaxLines_FilteredRun_FooterNamesTheFilteredLog()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>())
            .Returns(NumberedLines(10) + "✗ dotnet build: 1 error\n");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(exitCode: 1, options: new OutputOptions(MaxLines: 3));

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Be(
            "line 1\nline 2\nline 3\n… 7 more lines (dtk log build --filtered)\n✗ dotnet build: 1 error\n");
    }

    [Fact]
    public async Task ProcessAsync_MaxLines_FilteredMultiWordRun_FooterNamesItsSlug()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>())
            .Returns(NumberedLines(10) + "✗ dotnet list package: 1 error\n");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(exitCode: 1, command: "dotnet list package", options: new OutputOptions(MaxLines: 3));

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Contain("… 7 more lines (dtk log list package --filtered)\n");
    }

    [Theory]
    [InlineData("dotnet stryker")]
    [InlineData("dotnet jb cleanupcode")]
    public async Task ProcessAsync_MaxLines_SnapshotOrReportFilter_FooterKeepsPlainDtkLog(string command)
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>())
            .Returns(NumberedLines(10) + "✗ " + command + ": 1 error\n");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(exitCode: 1, command: command, options: new OutputOptions(MaxLines: 3));

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Contain("… 7 more lines (dtk log)\n");
    }

    [Fact]
    public async Task ProcessAsync_MaxLines_FromSavedLog_FooterSaysRerunWithoutMaxLines()
    {
        // The reader is already in dtk log … --filtered: the same command without the cap prints the cut lines.
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>())
            .Returns(NumberedLines(10) + "✗ dotnet build: 1 error\n");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(exitCode: 1, options: new OutputOptions(MaxLines: 3)) with { FromSavedLog = true };

        await sut.ProcessAsync(request, NullTeeSession.Instance);

        writer.ToString().Should().Be(
            "line 1\nline 2\nline 3\n… 7 more lines (rerun without --max-lines)\n✗ dotnet build: 1 error\n");
    }

    [Fact]
    public async Task ProcessAsync_MaxLines_FromSavedTestLogWithOptions_FooterSaysRerunWithoutMaxLines()
    {
        var filter = new FakeContextualFilter(new FilterResult(NumberedLines(10) + "✗ dotnet test: 1 failed\n"));
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = ContextualRequest(filter, new TestOptions(Names: true, ShowOutput: true), 1) with
        {
            Options = new OutputOptions(MaxLines: 3),
            FromSavedLog = true
        };

        await sut.ProcessAsync(request, NullTeeSession.Instance);

        writer.ToString().Should().Contain("… 7 more lines (rerun without --max-lines)\n");
    }

    [Theory]
    [InlineData(true, false, "… 7 more lines (dtk log test --filtered --names)")]
    [InlineData(false, true, "… 7 more lines (dtk log test --filtered --show-output)")]
    [InlineData(true, true, "… 7 more lines (dtk log test --filtered --names --show-output)")]
    [InlineData(false, false, "… 7 more lines (dtk log test --filtered)")]
    public async Task ProcessAsync_MaxLines_TestOptions_FooterCarriesThem(bool names, bool showOutput, string footer)
    {
        var filter = new FakeContextualFilter(new FilterResult(NumberedLines(10) + "✗ dotnet test: 1 failed\n"));
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = ContextualRequest(filter, new TestOptions(Names: names, ShowOutput: showOutput), 1) with
        {
            Options = new OutputOptions(MaxLines: 3)
        };

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Be($"line 1\nline 2\nline 3\n{footer}\n✗ dotnet test: 1 failed\n");
    }

    [Fact]
    public async Task ProcessAsync_MaxLines_BuildWithTestOptionsInItsContext_FooterIsUnaffected()
    {
        var filter = new FakeContextualFilter(new FilterResult(NumberedLines(10) + "✗ dotnet build: 1 error\n"));
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(exitCode: 1, options: new OutputOptions(MaxLines: 3)) with
        {
            Filter = filter,
            Context = new FilterContext { Test = new TestOptions(Names: true, ShowOutput: true) }
        };

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Contain("… 7 more lines (dtk log build --filtered)\n");
    }

    private const string CondensedListing =
        "FAILURES (2), one line each:\n  MyTests.A — boom (Test.cs:1)\n  MyTests.B — boom (Test.cs:2)\n"
        + "✗ dotnet test: 2 failed, 0 passed (1 project, 0.01s)\n";

    [Fact]
    public async Task ProcessAsync_CondensedResultThatFits_GetsAPointerLineBeforeTheStatusLine()
    {
        var filter = new FakeContextualFilter(new FilterResult(CondensedListing) { Condensed = true });
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = ContextualRequest(filter, TestOptions.None, 1) with
        {
            Options = new OutputOptions(MaxLines: 3)
        };

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Be(
            "FAILURES (2), one line each:\n  MyTests.A — boom (Test.cs:1)\n  MyTests.B — boom (Test.cs:2)\n"
            + "… one line per failure (dtk log test --filtered)\n"
            + "✗ dotnet test: 2 failed, 0 passed (1 project, 0.01s)\n");
    }

    [Fact]
    public async Task ProcessAsync_CondensedResultThatIsCut_GetsOnlyTheCapFooter()
    {
        var filter = new FakeContextualFilter(new FilterResult(CondensedListing) { Condensed = true });
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = ContextualRequest(filter, TestOptions.None, 1) with
        {
            Options = new OutputOptions(MaxLines: 2)
        };

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Be(
            "FAILURES (2), one line each:\n  MyTests.A — boom (Test.cs:1)\n"
            + "… 1 more line (dtk log test --filtered)\n"
            + "✗ dotnet test: 2 failed, 0 passed (1 project, 0.01s)\n");
    }

    [Fact]
    public async Task ProcessAsync_CondensedResultWithNoLog_PointerSaysRerunWithoutMaxLines()
    {
        var filter = new FakeContextualFilter(new FilterResult(CondensedListing) { Condensed = true });
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = ContextualRequest(filter, TestOptions.None, 1) with
        {
            Options = new OutputOptions(MaxLines: 3)
        };

        await sut.ProcessAsync(request, NullTeeSession.Instance);

        writer.ToString().Should().Contain(
            "  MyTests.B — boom (Test.cs:2)\n… one line per failure (rerun without --max-lines)\n✗ dotnet test:");
    }

    [Fact]
    public async Task ProcessAsync_Notes_GoBeforeTheTeeWarningAndTheStatusLine()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("a\n✗ dotnet build: 1 error\n");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(exitCode: 1, options: new OutputOptions(TeePath: "out/raw.log")) with
        {
            Notes = ["⚠ note one", "⚠ note two"],
            RawCopyFailure = "disk"
        };

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Be(
            "a\n⚠ note one\n⚠ note two\n⚠ --tee: could not write out/raw.log: disk\n✗ dotnet build: 1 error\n");
    }

    [Fact]
    public async Task ProcessAsync_RawCopyFailure_IsShownUnderQuiet()
    {
        // Quiet drops dtk's meta-output, but not news that the evidence the user asked for is incomplete.
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("✓ dotnet build\n");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(options: new OutputOptions(Quiet: true, TeePath: "raw.log")) with
        {
            RawCopyFailure = "disk full"
        };

        await sut.ProcessAsync(request, NullTeeSession.Instance);

        writer.ToString().Should().Be("⚠ --tee: could not write raw.log: disk full\n✓ dotnet build\n");
    }

    [Fact]
    public async Task ProcessAsync_RawTailFallbackOfEmptyRaw_WritesOnlyTheStatusLine()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);

        await sut.ProcessAsync(Request(raw: "", exitCode: 7), NullTeeSession.Instance);

        writer.ToString().Should().Be("✗ dotnet build failed (exit 7)\n");
    }

    [Fact]
    public async Task ProcessAsync_ShowLogHint_PrecedesStatusLine()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("detail\n✓ dotnet build (1 project)\n");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(options: new OutputOptions(ShowLogHint: true));

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Be("detail\n[full output: /x.log]\n✓ dotnet build (1 project)\n");
    }

    [Fact]
    public async Task ProcessAsync_ShowLogHintOnASingleLineOutput_PrecedesThatLine()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("✓ dotnet build (1 project)\n");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(options: new OutputOptions(ShowLogHint: true));

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Be("[full output: /x.log]\n✓ dotnet build (1 project)\n");
    }

    [Fact]
    public async Task ProcessAsync_VeryVerbose_StatusLineStillLast()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("detail\n✓ dotnet build (1 project)\n");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(raw: "raw text\n", options: new OutputOptions(VerbosityLevel: 2, ShowLogHint: true));

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        // The --vv dump is written with WriteLineAsync, so its lines end in the platform newline (CRLF on Windows).
        var text = writer.ToString().ReplaceLineEndings("\n");
        text.Should().StartWith("[raw output]\n");
        text.Should().EndWith("detail\n[full output: /x.log]\n✓ dotnet build (1 project)\n");
    }

    [Fact]
    public async Task ProcessAsync_EmojiDisabled_RawTailWarningUsesAscii()
    {
        _configProvider.LoadAsync(Arg.Any<CancellationToken>())
            .Returns(DtkConfig.Default with { Display = new DisplayConfig(Emoji: false) });
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);

        await sut.ProcessAsync(Request(raw: "a\n"), NullTeeSession.Instance);

        var lines = writer.ToString().TrimEnd('\n').Split('\n');
        lines[^1].Should().StartWith("WARN: ");
        writer.ToString().Should().NotContain("⚠");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n\n")]
    public async Task ProcessAsync_EmptyFilterOutputOnSuccessWithNothingInRaw_WritesNoOutputStatusLine(string raw)
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);

        await sut.ProcessAsync(Request(raw: raw, command: "dotnet restore"), NullTeeSession.Instance);

        writer.ToString().Should().Be("✓ dotnet restore (no output)\n");
        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.Outcome == RunOutcome.RawTailFallback),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_EmptyRawWithAStatusLineOut_RecordsZeroSavedTokens()
    {
        // The filter's own confirmation line costs more tokens than the empty raw output it replaces, so the
        // unclamped difference is negative and gain would report a loss for a run that saved nothing.
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("✓ dotnet format (nothing to format)\n");

        await _sut.ProcessAsync(Request(raw: "", command: "dotnet format"), NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.SavedTokens == 0 && Math.Abs(r.SavingsPercentage) < 0.001),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_EmptyFilterOutputOnFailureWithWhitespaceRaw_WritesOnlyTheFailureLine()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);

        await sut.ProcessAsync(Request(raw: "  \n", exitCode: 2), NullTeeSession.Instance);

        writer.ToString().Should().Be("✗ dotnet build failed (exit 2)\n");
    }

    [Fact]
    public async Task ProcessAsync_FilterFaultedOnFailure_WritesFullRawThenStatusLine()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Throws(new InvalidOperationException("boom"));
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);

        await sut.ProcessAsync(Request(raw: "a\nb\n", exitCode: 1), NullTeeSession.Instance);

        writer.ToString().Should().Be("a\nb\n✗ dotnet build failed (exit 1)\n");
        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.Outcome == RunOutcome.FilterFaulted),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_FilterFaultedWithLogHint_PutsTheHintBetweenRawAndStatusLine()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Throws(new InvalidOperationException("boom"));
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = Request(raw: "a\nb\n", exitCode: 1, options: new OutputOptions(ShowLogHint: true));

        await sut.ProcessAsync(request, SessionWithHint("[full output: /x.log]"));

        writer.ToString().Should().Be("a\nb\n[full output: /x.log]\n✗ dotnet build failed (exit 1)\n");
    }

    [Fact]
    public async Task ProcessAsync_FilterFaulted_WritesTheWholeRawNotJustTheTail()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Throws(new InvalidOperationException("boom"));
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var raw = string.Join('\n', Enumerable.Range(0, 60).Select(i => $"line {i}"));

        await sut.ProcessAsync(Request(raw: raw, exitCode: 1), NullTeeSession.Instance);

        var lines = writer.ToString().TrimEnd('\n').Split('\n');
        lines.Should().HaveCount(61);
        lines[0].Should().Be("line 0");
        lines[59].Should().Be("line 59");
        lines[^1].Should().Be("✗ dotnet build failed (exit 1)");
    }

    [Theory]
    [InlineData("a\n", "a\n⚠ dotnet build: output not recognized, raw tail shown above\n")]
    [InlineData("", "✓ dotnet build (no output)\n")]
    public async Task ProcessAsync_FilterFaultedOnSuccess_EndsWithTheFallbackStatusLine(string raw, string expected)
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Throws(new InvalidOperationException("boom"));
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);

        await sut.ProcessAsync(Request(raw: raw), NullTeeSession.Instance);

        writer.ToString().Should().Be(expected);
        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.Outcome == RunOutcome.FilterFaulted),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_PrefersFilterFaulted_WhenBothConditionsOverlap()
    {
        // A faulted filter yields the raw text unchanged, so when that raw text is itself
        // whitespace on a failed command BOTH conditions hold. Faulted must win — this ordering
        // is deliberate and is the one rule in the pipeline that is not incidental.
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Throws(new InvalidOperationException("boom"));

        await _sut.ProcessAsync(Request(raw: "   ", exitCode: 1), NullTeeSession.Instance);

        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.Outcome == RunOutcome.FilterFaulted),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_TrackingThrows_DoesNotSurfaceException()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");
        _tracker.RecordAsync(Arg.Any<CommandRecord>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("db error"));

        var act = async () => await _sut.ProcessAsync(Request(), NullTeeSession.Instance);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ProcessAsync_TeeThrows_DoesNotSurfaceExceptionAndKeepsTheExitCode()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");
        var session = Substitute.For<ITeeSession>();
        session.Writer.Returns(TextWriter.Null);
        session.FinalizeAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("io error"));

        var exitCode = await _sut.ProcessAsync(Request(exitCode: 5), session);

        exitCode.Should().Be(5);
    }

    [Fact]
    public async Task ProcessAsync_TrackingDisabled_RecordsNothing()
    {
        _configProvider.LoadAsync(Arg.Any<CancellationToken>())
            .Returns(DtkConfig.Default with { Tracking = DtkConfig.Default.Tracking with { Enabled = false } });
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");

        await _sut.ProcessAsync(Request(), NullTeeSession.Instance);

        await _tracker.DidNotReceive().RecordAsync(Arg.Any<CommandRecord>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_NormalizesOptions_WhenCallerPassesUnnormalizedQuiet()
    {
        // A Task-5 caller could pass Quiet: true without also calling .Normalized(). The pipeline
        // must not trust the caller's Options as-is — it normalizes defensively so quiet mode is
        // enforced by construction, not by convention.
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");
        var request = new FilteredOutputRequest(
            _filter, "raw output", 0, "build", "dotnet build", RunSource.Run,
            new OutputOptions(VerbosityLevel: 2, ShowLogHint: true, Quiet: true),
            Stopwatch.GetTimestamp());

        await sut.ProcessAsync(request, NullTeeSession.Instance);

        writer.ToString().Should().NotContain("[raw output]");
    }

    [Fact]
    public async Task ProcessAsync_FinalizesBeforeBuildingTheFallback_SoTheHintAppearsInsideIt()
    {
        // Finalize must run before the raw-tail fallback is built, because the fallback embeds the
        // hint finalize returns. The other hint tests in this file take the normal (non-fallback)
        // branch — empty filter output on a non-zero exit code is what forces the fallback branch
        // instead — so only this test can pin the ordering: reordering the finalize call to run
        // after the fallback is built makes this test fail (verified manually) while leaving every
        // other test in the file green, since none of them observe a hint inside a fallback.
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("");
        var session = Substitute.For<ITeeSession>();
        session.Writer.Returns(TextWriter.Null);
        session.FinalizeAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns("[full output: /tee/x.log]");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var request = new FilteredOutputRequest(
            _filter, "", 1, "build", "dotnet build", RunSource.Run,
            new OutputOptions(VerbosityLevel: 0, ShowLogHint: true, Quiet: false),
            Stopwatch.GetTimestamp());

        await sut.ProcessAsync(request, session);

        writer.ToString().Should().Contain("[full output: /tee/x.log]");
    }

    [Fact]
    public async Task ProcessAsync_FinalizesTheSessionWithTheRequestsExitCode()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");
        var session = Substitute.For<ITeeSession>();
        session.Writer.Returns(TextWriter.Null);
        session.FinalizeAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns("[full output: /tee/x.log]");

        var request = Request(exitCode: 1, source: RunSource.Pipe);
        await _sut.ProcessAsync(request, session);

        await session.Received(1).FinalizeAsync(request.ExitCode, Arg.Any<CancellationToken>());
    }

    private static DtkConfig TrackingOff =>
        DtkConfig.Default with { Tracking = DtkConfig.Default.Tracking with { Enabled = false } };

    [Fact]
    public async Task BeginAsync_TrackingDisabled_DoesNotWarmTheTracker()
    {
        _configProvider.LoadAsync(Arg.Any<CancellationToken>()).Returns(TrackingOff);

        var prepared = await _sut.BeginAsync();
        await prepared.WarmUp.WhenReadyAsync();

        await _tracker.DidNotReceive().WarmUpAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BeginAsync_TrackingEnabled_WarmsTheTrackerOnce()
    {
        var prepared = await _sut.BeginAsync();
        await prepared.WarmUp.WhenReadyAsync();

        await _tracker.Received(1).WarmUpAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_WithPreparedRun_DoesNotLoadConfigAgain()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");
        var prepared = await _sut.BeginAsync();
        _configProvider.ClearReceivedCalls();

        await _sut.ProcessAsync(Request(), NullTeeSession.Instance, prepared);

        await _configProvider.DidNotReceive().LoadAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_WithPreparedRun_TracksUnderThePreparedConfig()
    {
        // A run is tracked under the settings it started with, whatever the file says by the end.
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");
        _configProvider.LoadAsync(Arg.Any<CancellationToken>()).Returns(TrackingOff);
        var prepared = new PreparedRun(DtkConfig.Default, TrackingWarmUp.None);

        await _sut.ProcessAsync(Request(), NullTeeSession.Instance, prepared);

        await _tracker.Received(1).RecordAsync(Arg.Any<CommandRecord>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_TrackerWarmUpThrows_KeepsOutputAndExitCodeAndStillRecords()
    {
        _tracker.WarmUpAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("db locked"));
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");
        await using var writer = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, writer, _configProvider);
        var prepared = await sut.BeginAsync();

        var exitCode = await sut.ProcessAsync(Request(exitCode: 3), NullTeeSession.Instance, prepared);

        exitCode.Should().Be(3);
        writer.ToString().Should().Be("filtered");
        await _tracker.Received(1).RecordAsync(Arg.Any<CommandRecord>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_RecordsTheCountersTotalWhenPresent()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");
        var counter = new ChunkedTokenCounter(TokenizerModel.Cl100kBase);
        counter.Append("raw output\nsecond line\n");
        counter.Finish("stderr text\n");
        var request = Request(raw: "raw output\nsecond line\nstderr text\n") with { InputTokenCounter = counter };

        await _sut.ProcessAsync(request, NullTeeSession.Instance);

        var expected = TokenEstimator.Estimate("raw output\nsecond line\nstderr text\n");
        await _tracker.Received(1).RecordAsync(
            Arg.Is<CommandRecord>(r => r.InputTokens == expected), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_FaultedCounter_RecordsNothingAndKeepsOutputAndExitCode()
    {
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");
        var counter = new ChunkedTokenCounter(TokenizerModel.Cl100kBase, 64,
            static (_, _) => throw new InvalidOperationException("no vocabulary"));
        counter.Finish(string.Empty);
        var output = new StringWriter();
        var sut = new FilteredOutputPipeline(_tracker, output, _configProvider);
        var request = Request(exitCode: 3) with { InputTokenCounter = counter };

        var exitCode = await sut.ProcessAsync(request, NullTeeSession.Instance);

        exitCode.Should().Be(3);
        output.ToString().Should().Be("filtered");
        await _tracker.DidNotReceive().RecordAsync(Arg.Any<CommandRecord>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_WaitsForTheTrackerWarmUpBeforeRecording()
    {
        // Loaded up front so a pipeline that skipped the wait would reach RecordAsync well inside
        // the delay below, instead of being held up by the vocabulary load and passing by accident.
        TokenEstimator.WarmUp();
        var warmUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tracker.WarmUpAsync(Arg.Any<CancellationToken>()).Returns(warmUp.Task);
        var warmUpFinishedWhenRecorded = false;
        _tracker.RecordAsync(Arg.Any<CommandRecord>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                warmUpFinishedWhenRecorded = warmUp.Task.IsCompleted;
                return Task.CompletedTask;
            });
        _filter.Apply(Arg.Any<string>(), Arg.Any<int>()).Returns("filtered");
        var prepared = await _sut.BeginAsync();

        var processing = _sut.ProcessAsync(Request(), NullTeeSession.Instance, prepared);
        await Task.Delay(200);
        warmUp.SetResult();
        await processing;

        warmUpFinishedWhenRecorded.Should().BeTrue();
    }
}
