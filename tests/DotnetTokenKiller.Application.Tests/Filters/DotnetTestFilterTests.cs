using System.Globalization;
using System.Reflection;
using System.Text;
using DotnetTokenKiller.Application.Filters;
using DotnetTokenKiller.Application.Helpers;
using DotnetTokenKiller.Application.Tests.Helpers;
using DotnetTokenKiller.Domain.Files;
using DotnetTokenKiller.Domain.Filters;
using DotnetTokenKiller.Domain.Text;
using FluentAssertions;

namespace DotnetTokenKiller.Application.Tests.Filters;

public class DotnetTestFilterTests
{
    private readonly DotnetTestFilter _sut = new("/test/project/root");

    [Fact]
    public Task Apply_AllPassFixture_MatchesSnapshot()
    {
        var fixture = LoadFixture("dotnet_test_all_pass.txt");
        var result = _sut.Apply(fixture, exitCode: 0);
        return Verify(result);
    }

    [Fact]
    public Task Apply_FailuresFixture_MatchesSnapshot()
    {
        var fixture = LoadFixture("dotnet_test_failures.txt");
        var result = _sut.Apply(fixture, exitCode: 1);
        return Verify(result);
    }

    [Fact]
    public void Apply_AllPassFixture_SavingsAtLeast90Percent()
    {
        var fixture = LoadFixture("dotnet_test_all_pass.txt");
        var result = _sut.Apply(fixture, exitCode: 0);
        var savings = 100.0 - (result.Length * 100.0 / fixture.Length);
        savings.Should().BeGreaterThanOrEqualTo(90.0, "test all-pass filter should achieve ≥90% savings");
    }

    [Fact]
    public void Apply_FailuresFixture_SavingsAtLeast70Percent()
    {
        var fixture = LoadFixture("dotnet_test_failures.txt");
        var result = _sut.Apply(fixture, exitCode: 1);
        var savings = 100.0 - (result.Length * 100.0 / fixture.Length);
        savings.Should().BeGreaterThanOrEqualTo(70.0, "test failures filter should achieve ≥70% savings");
    }

    [Theory]
    [InlineData("MSBuild version 17.11")]
    [InlineData("Microsoft (R) Test Execution")]
    [InlineData("Copyright (c) Microsoft")]
    [InlineData("Starting test execution, please wait...")]
    [InlineData("A total of 1 test files matched")]
    [InlineData("Determining projects to restore")]
    public void Apply_AllPassFixture_DoesNotContainNoiseLine(string noiseLine)
    {
        var fixture = LoadFixture("dotnet_test_all_pass.txt");
        _sut.Apply(fixture, exitCode: 0).Should().NotContain(noiseLine);
    }

    [Fact]
    public Task Apply_ZeroTestsFixture_MatchesSnapshot()
    {
        var fixture = LoadFixture("dotnet_test_zero.txt");
        var result = _sut.Apply(fixture, exitCode: 0);
        return Verify(result);
    }

    [Fact]
    public void Apply_ZeroFixture_NamesFilterAndAssembly()
    {
        var fixture = LoadFixture("dotnet_test_zero.txt");
        _sut.Apply(fixture, exitCode: 0).Should().Be(
            "⚠ dotnet test: no test matched filter FullyQualifiedName~NonExistentTest (DotnetTokenKiller.Domain.Tests.dll)\n");
    }

    [Fact]
    public void Apply_MultiProjectZeroFixture_NamesFilterAndEveryAssemblyInOrder()
    {
        // Real two-project run: both assemblies print the same filter, B.Tests ran first.
        var fixture = LoadFixture("dotnet_test_multiproject_zero.txt");
        _sut.Apply(fixture, exitCode: 0).Should().Be(
            "⚠ dotnet test: no test matched filter FullyQualifiedName~NonExistentTest (B.Tests.dll, A.Tests.dll)\n");
    }

    [Fact]
    public void Apply_NoTestAvailableFixture_NamesAssemblyWithoutFilter()
    {
        // A test project without a registered adapter: VSTest says "No test is available in <dll>.", and no
        // filter was given, so there is none to name.
        var fixture = LoadFixture("dotnet_test_no_test_available.txt");
        _sut.Apply(fixture, exitCode: 0).Should().Be("⚠ dotnet test: no test found (C.NoAdapter.dll)\n");
    }

    [Fact]
    public void Apply_NoTestMatchesDifferingFiltersAndRepeatedAssembly_UsesFirstFilterAndEachAssemblyOnce()
    {
        const string input = """
                             No test matches the given testcase filter `Name~First` in /r/A.Tests/bin/Debug/net10.0/A.Tests.dll
                             No test matches the given testcase filter `Name~Second` in /r/B.Tests/bin/Debug/net10.0/B.Tests.dll
                             No test matches the given testcase filter `Name~Second` in /r/A.Tests/bin/Debug/net10.0/A.Tests.dll

                             """;

        _sut.Apply(input, exitCode: 0).Should().Be("⚠ dotnet test: no test matched filter Name~First (A.Tests.dll, B.Tests.dll)\n");
    }

    [Fact]
    public void Apply_NoTestMatchesWindowsPathWithSpaces_NamesTheFileOnly()
    {
        const string input =
            "No test matches the given testcase filter `Category=Slow & Name~X` in C:\\My Repo\\tests\\My Tests\\bin\\Debug\\net10.0\\My Tests.dll\r\n";

        _sut.Apply(input, exitCode: 0).Should().Be("⚠ dotnet test: no test matched filter Category=Slow & Name~X (My Tests.dll)\n");
    }

    [Fact]
    public void Apply_NullInput_ReturnsEmpty()
    {
        _sut.Apply(null!, exitCode: 0).Should().BeEmpty();
    }

    [Fact]
    public void Apply_EmptyInput_ReturnsEmpty()
    {
        _sut.Apply(string.Empty, exitCode: 0).Should().BeEmpty();
    }

    [Fact]
    public void Apply_FailureWithSubMillisecondDuration_IsIncluded()
    {
        // xUnit reports durations < 1ms as "[< 1 ms]" — ensure these are captured
        const string input = """
                               A total of 1 test files matched the specified pattern.

                               Failed MyTests.Throws_InvalidOperation [< 1 ms]
                               Error Message:
                                System.InvalidOperationException : Simulated failure
                               Stack Trace:
                                  at MyTests.Throws_InvalidOperation() in /path/to/Test.cs:line 10

                             Failed!  - Failed:     1, Passed:     0, Skipped:     0, Total:     1, Duration: 1 ms - Tests.dll
                             """;

        var result = new DotnetTestFilter().Apply(input, exitCode: 1);
        result.Should().Contain("Throws_InvalidOperation");
        result.Should().Contain("InvalidOperationException");
    }

    [Fact]
    public void Apply_ContentWithNoSummaryLine_ReturnsEmpty()
    {
        // Covers FormatOutput ProjectCount==0 path (lines 168-169)
        const string input = "Some test runner output without a summary line";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().BeEmpty();
    }

    [Fact]
    public void Apply_SummaryWithDurationInSeconds_ParsedCorrectly()
    {
        // Asserts the whole line, not just "passed": the rendered elapsed time is the only place
        // the "s" arm of NormalizeDurationToMs is observable, so a loose assertion would let any
        // multiplier mutation (or deletion of the arm) survive.
        const string input = "Passed!  - Failed: 0, Passed: 3, Skipped: 0, Total: 3, Duration: 2.5 s - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("✓ dotnet test: 3 passed (1 project, 2.50s)\n");
    }

    [Fact]
    public void Apply_SummaryWithDurationInMinutes_ParsedCorrectly()
    {
        const string input = "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: 1 m - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("✓ dotnet test: 1 passed (1 project, 1m00s)\n");
    }

    [Fact]
    public void Apply_SummaryWithDurationInHours_ParsedCorrectly()
    {
        const string input = "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: 1 h - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("✓ dotnet test: 1 passed (1 project, 1h00m00s)\n");
    }

    [Fact]
    public void Apply_SummaryWithSkippedTests_IncludesSkippedCountInOutput()
    {
        const string input = "Passed!  - Failed: 0, Passed: 5, Skipped: 2, Total: 7, Duration: 10 ms - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("✓ dotnet test: 5 passed, 2 skipped (1 project, 0.01s)\n");
    }

    [Fact]
    public void Apply_SingleProject_UsesSingularProjectForm()
    {
        const string input = "Passed!  - Failed: 0, Passed: 4, Skipped: 0, Total: 4, Duration: 100 ms - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("✓ dotnet test: 4 passed (1 project, 0.10s)\n");
    }

    [Fact]
    public void Apply_FrenchCulture_RendersTheDurationWithADecimalPoint()
    {
        // "0,02s" cost a French-locale user about 670 summaries: the number followed the system culture.
        using var _ = new CultureScope("fr-FR");
        const string input = "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: 20 ms - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("✓ dotnet test: 1 passed (1 project, 0.02s)\n");
    }

    [Theory]
    [InlineData("Duration: 89 ms", "0.09s")]
    [InlineData("Duration: 2.5 s", "2.50s")]
    [InlineData("Duration: 1 s", "1s")]
    [InlineData("Duration: 12 s", "12s")]
    [InlineData("Duration: 1 m", "1m00s")]
    [InlineData("Duration: 1 m 40 s", "1m40s")]
    [InlineData("Duration: 1 h 2 m 3 s", "1h02m03s")]
    public void Apply_VsTestSummaryDuration_KeepsThePrecisionTheSummaryGives(string duration, string expected)
    {
        // VSTest prints whole units (`Duration: 1 s`, `1 m 40 s`), so "1.00s" or "100.00s" would claim
        // a precision the summary never had.
        var input = $"Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, {duration} - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be($"✓ dotnet test: 1 passed (1 project, {expected})\n");
    }

    [Theory]
    [InlineData("1 s", "250 ms", "1s")]
    [InlineData("250 ms", "1 s", "1s")]
    [InlineData("250 ms", "1.5 s", "1.75s")]
    [InlineData("1000 ms", "250 ms", "1.25s")]
    public void Apply_SummedAssemblyDurations_AreExactOnlyWhenEveryOneWas(string first, string second, string expected)
    {
        var input = $"""
                     Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: {first} - A.Tests.dll
                     Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: {second} - B.Tests.dll
                     """;

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be($"✓ dotnet test: 2 passed (2 projects, {expected})\n");
    }

    [Theory]
    [InlineData("duration: 2.3s", "2.30s")]
    [InlineData("duration: 343ms", "0.34s")]
    [InlineData("duration: 2s", "2s")]
    public void Apply_TerminalLoggerSummaryDuration_KeepsThePrecisionTheSummaryGives(string duration, string expected)
    {
        var input = $"Test summary: total: 3, failed: 0, succeeded: 3, skipped: 0, {duration}";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be($"✓ dotnet test: 3 passed (1 project, {expected})\n");
    }

    [Fact]
    public void Apply_SubMillisecondSummaryFixture_RendersTheNormalStatusLine()
    {
        // VSTest prints "Duration: < 1 ms" when a project's run took under a millisecond. The fixture is a real
        // capture of a one-test xUnit project with its path replaced, EXCEPT that duration token: the run was
        // repeated about seventy times (xUnit pass and skip, NUnit, MSTest) and never printed it (xUnit's fastest
        // run reads "1 ms"), so "9 ms" was replaced by VSTest's literal "< 1 ms" (ConsoleLogger.GetFormattedDurationString).
        var result = _sut.Apply(LoadFixture("dotnet_test_duration_under_1ms.txt"), exitCode: 0);

        result.Should().Be("✓ dotnet test: 1 passed (1 project, 0.00s) · 0 build warnings\n");
    }

    [Theory]
    [InlineData("250 ms", "0.25s")]
    [InlineData("1.5 s", "1.50s")]
    [InlineData("1 s", "1s")]
    public void Apply_SubMillisecondSummaryBesideAnother_CountsAsZeroAndLeavesExactnessToTheOther(
        string other, string expected)
    {
        var input = $"""
                     Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: < 1 ms - A.Tests.dll
                     Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: {other} - B.Tests.dll
                     """;

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be($"✓ dotnet test: 2 passed (2 projects, {expected})\n");
    }

    [Fact]
    public void Apply_SubMillisecondFailedSummary_RendersTheFailureReport()
    {
        const string input =
            "Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: < 1 ms - Tests.dll";

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Be("FAILURES (1):\n✗ dotnet test: 1 failed, 0 passed (1 project, 0.00s)\n");
    }

    [Theory]
    [InlineData("1 s", "1.3s", "1.30s")]
    [InlineData("500 ms", "2s", "2s")]
    public void Apply_TerminalLoggerTotalBesideAssemblySummary_TakesTheTotalsExactness(
        string assemblyDuration, string terminalDuration, string expected)
    {
        // The terminal logger's whole-run total replaces the per-assembly durations, so it also replaces what
        // they said about their precision: a whole-second VSTest line must not make "1.3s" read "1s", and an
        // exact assembly line must not make "2s" read "2.00s".
        var input = $"""
                     Passed!  - Failed: 0, Passed: 3, Skipped: 0, Total: 3, Duration: {assemblyDuration} - Tests.dll
                     Test summary: total: 3, failed: 0, succeeded: 3, skipped: 0, duration: {terminalDuration}
                     """;

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be($"✓ dotnet test: 3 passed (1 project, {expected})\n");
    }

    [Fact]
    public void Apply_ConsoleLoggerTotalTime_IsExact()
    {
        const string input = """
                             Test Run Successful.
                             Total tests: 2
                                  Passed: 2
                              Total time: 0.4814 Seconds
                             """;

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("✓ dotnet test: 2 passed (1 project, 0.48s)\n");
    }

    [Fact]
    public void Apply_MoreThanMaxFailures_ShowsPlusMoreLine()
    {
        // Covers Failures.Count > MaxFailures path (lines 202-204)
        var sb = new StringBuilder();
        for (var i = 0; i < 16; i++)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"  Failed MyTests.TestMethod{i} [1 ms]")
                .AppendLine("  Error Message:")
                .AppendLine(CultureInfo.InvariantCulture, $"    Assertion failed for test {i}")
                .AppendLine("  Stack Trace:")
                .AppendLine(CultureInfo.InvariantCulture,
                    $"    at MyTests.TestMethod{i}() in /path/Test.cs:line {i + 1}");
        }

        sb.AppendLine("Failed!  - Failed: 16, Passed: 0, Skipped: 0, Total: 16, Duration: 100 ms - Tests.dll");

        var result = _sut.Apply(sb.ToString(), exitCode: 1);

        result.Should().Contain("+1 more failures");
    }

    [Fact]
    public void Apply_FailureWithNoErrorMessage_HandlesEmptyMessageGracefully()
    {
        // Covers CompactMessage with empty lines list (lines 228-229)
        // The failure header is immediately followed by the Stack Trace label (no error message content)
        const string input = """
                               Failed MyTests.EmptyMessageTest [1 ms]
                               Error Message:
                               Stack Trace:
                                  at MyTests.EmptyMessageTest() in /path/Test.cs:line 42

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("EmptyMessageTest");
    }

    [Fact]
    public void Apply_FailureHeaderAsLastLine_CovershortCircuitCondition()
    {
        // Covers i >= lines.Length short-circuit in ParseFailure (conditions at lines 75, 84).
        // A parsed failure now renders even without a trailing summary (crashed-host scenario),
        // so the run reports the failure instead of collapsing to empty.
        const string input = "  Failed MyTests.LastLineTest [1 ms]";

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("LastLineTest").And.Contain("FAILURES (1)");
    }

    [Fact]
    public void Apply_FailuresWithSkippedTests_IncludesSkippedInSummaryLine()
    {
        // Covers TotalSkipped > 0 true branch inside FormatFailures (condition at line 206)
        const string input = """
                               Failed MyTests.FailingTest [1 ms]
                               Error Message:
                                 Assert failed
                               Stack Trace:
                                  at MyTests.FailingTest() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 0, Skipped: 3, Total: 4, Duration: 50 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Be(
            """
            FAILURES (1):
              MyTests.FailingTest [1 ms]
                Assert failed
                at ../../../path/Test.cs:line 1
            ✗ dotnet test: 1 failed, 0 passed, 3 skipped (1 project, 0.05s)

            """);
    }

    [Fact]
    public void Apply_SingleProjectWithFailures_UsesSingularProjectInSummary()
    {
        // Covers (ProjectCount == 1 ? "" : "s") true branch in FormatFailures summary (condition at line 206)
        const string input = """
                               Failed MyTests.FailingTest [1 ms]
                               Error Message:
                                 Assert failed
                               Stack Trace:
                                  at MyTests.FailingTest() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 50 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Be(
            """
            FAILURES (1):
              MyTests.FailingTest [1 ms]
                Assert failed
                at ../../../path/Test.cs:line 1
            ✗ dotnet test: 1 failed, 0 passed (1 project, 0.05s)

            """);
    }

    [Fact]
    public void Apply_FailuresWithMultipleProjects_UsesPluralProjectInSummary()
    {
        // Covers (ProjectCount == 1 ? "" : "s") false branch in FormatFailures summary (line 206)
        const string input = """
                               Failed MyTests.FailingTest [1 ms]
                               Error Message:
                                 Assert failed
                               Stack Trace:
                                  at MyTests.FailingTest() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 2, Skipped: 0, Total: 3, Duration: 100 ms - Tests1.dll
                             Failed!  - Failed: 0, Passed: 3, Skipped: 0, Total: 3, Duration: 50 ms - Tests2.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        // Pins the accumulator arithmetic across both summaries: passed 2+3, duration 100+50ms,
        // project count 1+1. A '+=' flipped to '-=' on any of them changes this string.
        result.Should().Be(
            """
            FAILURES (1):
              MyTests.FailingTest [1 ms]
                Assert failed
                at ../../../path/Test.cs:line 1
            ✗ dotnet test: 1 failed, 5 passed (2 projects, 0.15s)

            """);
    }

    [Fact]
    public void NormalizeDurationToMs_UnknownUnit_ReturnsValueUnchanged()
    {
        // Covers default arm (line 251) of NormalizeDurationToMs switch via reflection
        var method = typeof(DotnetTestFilter)
            .GetMethod("NormalizeDurationToMs", BindingFlags.NonPublic | BindingFlags.Static)!;

        var result = (double)method.Invoke(null, [42.0, "x"])!;

        result.Should().Be(42.0);
    }

    [Fact]
    public void Apply_ZeroTestsFromAllSummariesZero_ReturnsZeroTestsMessage()
    {
        // Covers the noTestEvidence guard's ProjectCount > 0 disjunct: an all-zero summary with no
        // explicit "No test matches"/"No test is available" line still reports "0 tests found".
        const string input = "Passed!  - Failed: 0, Passed: 0, Skipped: 0, Total: 0, Duration: 5 ms - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("⚠ dotnet test: 0 tests found\n");
    }

    [Fact]
    public void Apply_DefaultRootPath_UsesEnvironmentCurrentDirectory()
    {
        // Kills null coalescing mutation (line 16): rootPath ?? Environment.CurrentDirectory
        var filter = new DotnetTestFilter();
        const string input = "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: 10 ms - T.dll";

        var result = filter.Apply(input, exitCode: 0);

        result.Should().Be("✓ dotnet test: 1 passed (1 project, 0.01s)\n");
    }

    [Fact]
    public void Apply_FailureParseLoop_IncrementMutationKilled()
    {
        // Kills i-- mutation (line 86) and loop condition mutation (line 84):
        // Stack trace with multiple frames — ensures loop increments forward
        const string input = """
                               Failed MyTests.MultiStackTest [5 ms]
                               Error Message:
                                 Assert.Equal() Failure
                               Stack Trace:
                                  at Internal.Method() in /path/to/Internal.cs:line 5
                                  at MyTests.MultiStackTest() in /path/to/Test.cs:line 42
                                  at MoreStack() in /path/to/Other.cs:line 99

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 5 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        // Verifies the first stack frame file reference is captured (Internal.cs:line 5)
        result.Should().Contain("line 5");
    }

    [Fact]
    public void Apply_FailureWithSourceRef_IncludesAtPrefix()
    {
        // Kills string mutation on sourceRef format (line 132)
        const string input = """
                               Failed MyTests.SourceRefTest [1 ms]
                               Error Message:
                                 Something failed
                               Stack Trace:
                                  at MyTests.SourceRefTest() in /test/project/root/Tests/Test.cs:line 42

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("at Tests/Test.cs:line 42");
    }

    [Fact]
    public void Apply_FailureDurationDisplayedInBrackets()
    {
        // Kills string mutation on duration format (line 155)
        const string input = """
                               Failed MyTests.DurationTest [42 ms]
                               Error Message:
                                 Boom
                               Stack Trace:
                                  at MyTests.DurationTest() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 42 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("[42 ms]");
    }

    [Fact]
    public void Apply_FailureHeaderLine_ContainsFailuresCount()
    {
        // Kills string mutation on "FAILURES ({count})" (line 216)
        const string input = """
                               Failed MyTests.Test1 [1 ms]
                               Error Message:
                                 boom

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().StartWith("FAILURES (1):");
    }

    [Fact]
    public void Apply_CompactMessage_OnlyExpected_NoCompaction()
    {
        // Kills logical mutation: expectedLine != null || actualLine != null (line 222)
        // When only Expected: exists but no Actual:, falls through to join path
        const string input = """
                               Failed MyTests.OnlyExpected [1 ms]
                               Error Message:
                                 Expected: 42
                               Stack Trace:
                                  at MyTests.OnlyExpected() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        // Should just join the message, not the compacted Expected/Actual form
        result.Should().Contain("Expected: 42");
        result.Should().NotContain("Actual:");
    }

    [Fact]
    public void Apply_CompactMessage_BothExpectedAndActual_CompactedFormat()
    {
        // Kills logical mutation on expectedLine && actualLine (line 222)
        const string input = """
                               Failed MyTests.AssertEqual [1 ms]
                               Error Message:
                                 Expected: "hello"
                                 Actual:   "world"
                               Stack Trace:
                                  at MyTests.AssertEqual() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("Expected:");
        result.Should().Contain("Actual:");
    }

    [Fact]
    public void Apply_ExactlyMaxFailures_NoMoreFailuresLine()
    {
        // Kills equality mutation: Failures.Count >= MaxFailures (line 201)
        var sb = new StringBuilder();
        for (var i = 0; i < 15; i++)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"  Failed MyTests.TestMethod{i} [1 ms]")
                .AppendLine("  Error Message:")
                .AppendLine(CultureInfo.InvariantCulture, $"    Assertion {i}")
                .AppendLine("  Stack Trace:")
                .AppendLine(CultureInfo.InvariantCulture,
                    $"    at MyTests.TestMethod{i}() in /path/Test.cs:line {i + 1}");
        }

        sb.AppendLine("Failed!  - Failed: 15, Passed: 0, Skipped: 0, Total: 15, Duration: 100 ms - Tests.dll");

        var result = _sut.Apply(sb.ToString(), exitCode: 1);

        result.Should().NotContain("more failures");
    }

    [Fact]
    public void Apply_NormalizeDuration_Seconds_CorrectConversion()
    {
        // Kills arithmetic mutation: value * 1_000 → value / 1_000 (line 235)
        const string input =
            "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: 2 s - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("✓ dotnet test: 1 passed (1 project, 2s)\n");
    }

    [Fact]
    public void Apply_NormalizeDuration_Minutes_CorrectConversion()
    {
        // Kills arithmetic mutation: value * 60_000 → value / 60_000 (line 236)
        const string input =
            "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: 3 m - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("✓ dotnet test: 1 passed (1 project, 3m00s)\n");
    }

    [Fact]
    public void Apply_NormalizeDuration_Hours_CorrectConversion()
    {
        // Kills arithmetic mutation: value * 3_600_000 → value / 3_600_000 (line 237)
        const string input =
            "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: 2 h - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("✓ dotnet test: 1 passed (1 project, 2h00m00s)\n");
    }

    [Fact]
    public void Apply_NormalizeDuration_Ms_ReturnsUnchanged()
    {
        // Kills string mutation on "ms" unit (line 234)
        const string input =
            "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: 500 ms - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Contain("0.50s");
    }

    [Fact]
    public void Apply_FailureSummaryLine_ContainsExactFormat()
    {
        // Kills string mutations in FormatFailures summary line (line 227)
        const string input = """
                               Failed MyTests.Fail [1 ms]
                               Error Message:
                                 boom

                             Failed!  - Failed: 1, Passed: 2, Skipped: 0, Total: 3, Duration: 100 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("✗ dotnet test: 1 failed, 2 passed");
    }

    [Fact]
    public void Apply_PassOutput_ContainsExactFormat()
    {
        // Kills string mutation on passed output format (line 180)
        const string input =
            "Passed!  - Failed: 0, Passed: 10, Skipped: 0, Total: 10, Duration: 200 ms - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Contain("dotnet test: 10 passed");
    }

    [Fact]
    public void Apply_FailedTestWithNoStackTraceLabel_StillParsesNextFailure()
    {
        // Kills statement mutation on loop index increment after missing StackTraceLabel (line 86)
        const string input = """
                               Failed MyTests.NoStack1 [1 ms]
                               Error Message:
                                 First error

                               Failed MyTests.NoStack2 [2 ms]
                               Error Message:
                                 Second error

                             Failed!  - Failed: 2, Passed: 0, Skipped: 0, Total: 2, Duration: 10 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("NoStack1");
        result.Should().Contain("NoStack2");
    }

    [Fact]
    public void Apply_NoTestsPattern_SetsZeroTestsFlag()
    {
        // Kills statement mutation on state.ZeroTestsFound = true (line 52)
        // "No test matches" pattern triggers the zero-tests path
        const string input = "No test matches the given testcase filter";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("⚠ dotnet test: 0 tests found (no assembly matched)\n");
    }

    [Fact]
    public void Apply_StackTraceLoopProcessesAllFrames()
    {
        // Kills equality mutation: i > lines.Length (line 84) and i-- mutation (line 86)
        // Multiple stack frames followed by a second failure — ensures loop exits correctly
        const string input = """
                               Failed MyTests.First [1 ms]
                               Error Message:
                                 First error
                               Stack Trace:
                                  at Layer1() in /path/L1.cs:line 10
                                  at Layer2() in /path/L2.cs:line 20
                                  at Layer3() in /path/L3.cs:line 30

                               Failed MyTests.Second [2 ms]
                               Error Message:
                                 Second error
                               Stack Trace:
                                  at MyTests.Second() in /path/T.cs:line 5

                             Failed!  - Failed: 2, Passed: 0, Skipped: 0, Total: 2, Duration: 10 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("First");
        result.Should().Contain("Second");
    }

    [Fact]
    public void Apply_PassedSingleProject_ContainsCheckmark()
    {
        // Kills string mutation on pass format (line 180) — verify ✓ prefix
        const string input =
            "Passed!  - Failed: 0, Passed: 5, Skipped: 0, Total: 5, Duration: 100 ms - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().StartWith("\u2713");
    }

    [Fact]
    public void Apply_CompactMessage_OnlyActual_UsesJoinedFormat()
    {
        // Kills logical mutation: expectedLine != null || actualLine != null (line 222)
        // Only "Actual:" present without "Expected:" — should use joined format
        const string input = """
                               Failed MyTests.OnlyActual [1 ms]
                               Error Message:
                                 Actual: 99
                               Stack Trace:
                                  at MyTests.OnlyActual() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("Actual: 99");
    }

    [Fact]
    public void Apply_FailuresSummaryLine_ContainsDotnetTestPrefix()
    {
        // Kills string mutation on summary format (line 227)
        const string input = """
                               Failed MyTests.Fail [1 ms]
                               Error Message:
                                 boom

                             Failed!  - Failed: 1, Passed: 3, Skipped: 0, Total: 4, Duration: 50 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("dotnet test:");
    }

    [Fact]
    public void Apply_TwoProjectsPass_UsesPluralProjectForm()
    {
        // Kills line 180 conditional (state.ProjectCount == 1 ? "" : "s") and string mutations
        // — always returning "" produces "2 project" without the "s"
        const string input = """
                             Passed!  - Failed: 0, Passed: 3, Skipped: 0, Total: 3, Duration: 100 ms - Tests1.dll
                             Passed!  - Failed: 0, Passed: 2, Skipped: 0, Total: 2, Duration: 50 ms - Tests2.dll
                             """;

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Contain("2 projects");
        result.Should().NotContain("1 project");
    }

    [Fact]
    public void Apply_FailureWithNoMessageContent_MessageIsEmpty()
    {
        // Kills string mutation on CompactMessage early return (line 216)
        // — mutation returns "Stryker was here!" instead of string.Empty
        const string input = """
                               Failed MyTests.NoContent [1 ms]
                               Error Message:
                               Stack Trace:
                                  at MyTests.NoContent() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("NoContent");
        result.Should().NotContain("Stryker was here!");
    }

    [Fact]
    public void Apply_CompactMessage_BothExpectedAndActual_BothAppearInOutput()
    {
        // Kills string mutation on line 227: $"{expectedLine}, {actualLine}" → ""
        // — mutation returns empty string instead of the combined message
        const string input = """
                               Failed MyTests.EqualityFail [1 ms]
                               Error Message:
                                 Expected: 42
                                 Actual:   99
                               Stack Trace:
                                  at MyTests.EqualityFail() in /path/Test.cs:line 10

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 5 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("Expected: 42, Actual: 99");
    }

    [Fact]
    public void Apply_CompactMessage_OnlyActual_NoLeadingComma()
    {
        // Kills line 222 logical mutation: && → ||
        // With || mutation: $"{null}, Actual: 99" = ", Actual: 99" — test verifies no leading comma
        const string input = """
                               Failed MyTests.OnlyActualTest [1 ms]
                               Error Message:
                                 Actual: 99
                               Stack Trace:
                                  at MyTests.OnlyActualTest() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("Actual: 99");
        result.Should().NotContain(", Actual: 99");
    }

    [Fact]
    public void Apply_FailureRegularMessage_ContentAppearsInOutput()
    {
        // Kills string mutation on CompactMessage fallback join (line 234)
        // — mutation returns "" from Truncate("") instead of the joined message lines
        const string input = """
                               Failed MyTests.RegularFail [1 ms]
                               Error Message:
                                 The quick brown fox assertion failed
                               Stack Trace:
                                  at MyTests.RegularFail() in /path/Test.cs:line 5

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 2 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain("quick brown fox assertion failed");
    }

    [Fact]
    public void Apply_OneProjectPass_UsesSingularProjectForm()
    {
        // Kills line 180 string mutation "" on the "s" branch — ensures "1 project" (not "1 projects")
        const string input =
            "Passed!  - Failed: 0, Passed: 7, Skipped: 0, Total: 7, Duration: 200 ms - Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Contain("1 project,");
        result.Should().NotContain("1 projects");
    }

    [Fact]
    public void Apply_TwoProjectsPassWithElapsed_ContainsElapsedTime()
    {
        // Kills string mutation on elapsed format inside FormatOutput (line 180 area)
        const string input = """
                             Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: 1000 ms - Tests1.dll
                             Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: 500 ms - Tests2.dll
                             """;

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Contain("1.50s");
        result.Should().Contain("2 projects");
    }

    [Fact]
    public void Apply_PartialSummaryThenCrash_NonZeroExitZeroFailed_ReturnsEmpty()
    {
        // Host crashed after printing a partial pass summary: ProjectCount > 0 and TotalFailed == 0,
        // but the exit code is non-zero, so the run did not actually succeed. "FAILURES (0):" would
        // look like a clean report and would prevent FilteredRunUseCase's raw-tail fallback from
        // ever firing.
        const string input = "Passed!  - Failed: 0, Passed: 3, Skipped: 0, Total: 3, Duration: 89 ms - Tests.dll";

        var result = _sut.Apply(input, exitCode: 134);

        result.Should().BeEmpty();
    }

    [Fact]
    public void Apply_MultiPartSummaryDuration_SumsAllParts()
    {
        // VSTest renders long runs as multi-part durations ("1 m 2 s"); the single-part parse
        // dropped every trailing part, so a 62 s run was reported as 60 s.
        const string input =
            "Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1, Duration: 1 m 2 s - Tests.dll";
        var result = _sut.Apply(input, exitCode: 0);
        result.Should().Contain("1m02s").And.NotContain("1m00s");
    }

    [Fact]
    public void Apply_SlowFailingTest_KeepsFailureDetail()
    {
        // Slow tests report second-scale durations ("[1 s]") that the ms-only header regex missed.
        const string raw =
            "  Failed MyTests.SlowTest [1 s]\n  Error Message:\n   Expected 1 but was 2.\nFailed!  - Failed:     1, Passed:     0, Skipped:     0, Total:     1, Duration: 1 s - MyTests.dll";
        var result = new DotnetTestFilter().Apply(raw, exitCode: 1);
        result.Should().Contain("SlowTest").And.Contain("Expected 1 but was 2");
    }

    [Fact]
    public void Apply_DotNet9MtpSummary_IsParsed()
    {
        // A lowercase MTP "failed" line with the terminal logger's one-line "Test summary:" (which a
        // real SDK prints for VSTest-mode runs, not MTP ones): each is parsed on its own.
        const string raw =
            "failed MyTests.T1 (12ms)\nTest summary: total: 10, failed: 1, succeeded: 9, skipped: 0, duration: 2.3s";
        var result = _sut.Apply(raw, exitCode: 1);

        // A bare MTP failure line carries no message, so the message row renders as indent-only.
        // Spelled with \n rather than a raw literal because that trailing indent is significant.
        result.Should().Be(
            "FAILURES (1):\n  MyTests.T1 [12ms]\n    \n✗ dotnet test: 1 failed, 9 passed (1 project, 2.30s)\n");
    }

    [Fact]
    public void Apply_MtpFailureWithStackFrame_ExtractsSourceReferenceAndMessage()
    {
        // MTP emits no "Error Message:"/"Stack Trace:" labels — the message and the stack frame
        // arrive as bare indented continuation lines. Nothing previously exercised the branch that
        // pulls a source ref out of those, so every mutant in it went unreached.
        const string raw = """
                           failed MyTests.T1 (12ms)
                             Assert.Equal() Failure
                             Expected: 1
                             Actual: 2
                             at MyTests.T1() in /path/to/Test.cs:line 42
                           Test summary: total: 2, failed: 1, succeeded: 1, skipped: 0, duration: 2.3s
                           """;

        var result = _sut.Apply(raw, exitCode: 1);

        result.Should().Be(
            """
            FAILURES (1):
              MyTests.T1 [12ms]
                Assert.Equal() Failure — Expected: 1, Actual: 2
                at ../../../path/to/Test.cs:line 42
            ✗ dotnet test: 1 failed, 1 passed (1 project, 2.30s)

            """);
    }

    [Fact]
    public void Apply_MtpFailureWithMultipleStackFrames_KeepsOnlyTheFirstSourceReference()
    {
        // Guards the string.IsNullOrEmpty(sourceRef) check: without it, the last frame would win.
        const string raw = """
                           failed MyTests.T2 (5ms)
                             boom
                             at Inner.Frame() in /path/to/First.cs:line 7
                             at MyTests.T2() in /path/to/Second.cs:line 99
                           Test summary: total: 1, failed: 1, succeeded: 0, skipped: 0, duration: 1s
                           """;

        var result = _sut.Apply(raw, exitCode: 1);

        result.Should().Contain("at ../../../path/to/First.cs:line 7")
            .And.NotContain("Second.cs");
    }

    [Fact]
    public void Apply_FailuresParsedButNoSummary_StillReportsFailures()
    {
        // Test host crashed before printing a summary — old code returned "" and lost the failures.
        // With no summary there is no project/elapsed context, so it must not fabricate "0 projects".
        // The exact assertion pins the empty trailing context: a mutant that seeds `context` with a
        // non-empty string instead of string.Empty would append it to this summary line.
        const string raw = "  Failed MyTests.T1 [15 ms]\n  Error Message:\n   boom";
        var result = new DotnetTestFilter().Apply(raw, exitCode: 1);
        result.Should().Be(
            "FAILURES (1):\n  MyTests.T1 [15 ms]\n    boom\n✗ dotnet test: 1 failed, 0 passed\n");
    }

    [Fact]
    public void Apply_MultiLineMessageWithoutExpectedActual_JoinsLinesWithSpaces()
    {
        // CompactMessage falls to string.Join(" ", lines) when neither Expected: nor Actual: is
        // present. A single-line message can't tell " " from "": this needs two message lines so
        // the separator is observable.
        const string input = """
                               Failed MyTests.Multi [1 ms]
                               Error Message:
                                 first part
                                 second part
                               Stack Trace:
                                  at MyTests.Multi() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Be(
            """
            FAILURES (1):
              MyTests.Multi [1 ms]
                first part second part
                at ../../../path/Test.cs:line 1
            ✗ dotnet test: 1 failed, 0 passed (1 project, 0.00s)

            """);
    }

    [Fact]
    public void Apply_SummaryReportsMoreFailuresThanParsedHeaders_UsesSummaryCount()
    {
        // failedCount = Math.Max(TotalFailed, Failures.Count). When the summary's failed count
        // exceeds the parsed headers, TotalFailed drives the number — so flipping its '+=' to '-='
        // (which Math.Max would otherwise mask when the two are equal) now changes the output.
        const string input = """
                               Failed MyTests.OnlyOneShown [1 ms]
                               Error Message:
                                 boom
                               Stack Trace:
                                  at MyTests.OnlyOneShown() in /path/Test.cs:line 1

                             Failed!  - Failed: 5, Passed: 0, Skipped: 0, Total: 5, Duration: 10 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Be(
            """
            FAILURES (5):
              MyTests.OnlyOneShown [1 ms]
                boom
                at ../../../path/Test.cs:line 1
            ✗ dotnet test: 5 failed, 0 passed (1 project, 0.01s)

            """);
    }

    [Fact]
    public void Apply_SummaryOnlyFailures_NoParsedHeaders_StillRendersFailureReport()
    {
        // A summary reporting failures with no per-test failure lines (Failures.Count == 0) must
        // still render. This pins the `TotalFailed > 0` half of the verdict condition, which the
        // `|| Failures.Count > 0` half masks whenever headers were parsed.
        const string input =
            "Failed!  - Failed: 2, Passed: 1, Skipped: 0, Total: 3, Duration: 20 ms - Tests.dll";

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Be("FAILURES (2):\n✗ dotnet test: 2 failed, 1 passed (1 project, 0.02s)\n");
    }

    [Fact]
    public void Apply_MtpSummaryReportsMoreFailuresThanHeaders_UsesSummaryCounts()
    {
        // Terminal-logger counterpart: pins AccumulateTerminalLoggerSummary's failed/skipped '+='
        // arithmetic by making the summary counts exceed the single parsed MTP failure line.
        const string input =
            "failed MyTests.T1 (5ms)\nTest summary: total: 8, failed: 3, succeeded: 3, skipped: 2, duration: 1s";

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Be(
            "FAILURES (3):\n  MyTests.T1 [5ms]\n    \n✗ dotnet test: 3 failed, 3 passed, 2 skipped (1 project, 1s)\n");
    }

    [Fact]
    public void Apply_ZeroExit_StrayFailureShapedLine_IsNotReportedAsFailure()
    {
        // A passing run (exit 0) whose output coincidentally contains a failure-shaped line must
        // never be rendered as failed — the exit code is the sole verdict.
        const string raw =
            "  Failed to connect [500 ms]\nPassed!  - Failed: 0, Passed: 3, Skipped: 0, Total: 3, Duration: 10 ms - Tests.dll";
        var result = new DotnetTestFilter().Apply(raw, exitCode: 0);
        result.Should().StartWith("✓").And.Contain("3 passed");
        result.Should().NotContain("FAILURES");
    }

    [Fact]
    public void Apply_SkippedOnlyFixture_ReportsSkippedCount()
    {
        // Real VSTest output of an xUnit project whose tests are all [Fact(Skip = …)]. VSTest then
        // prints "Skipped!" where it would print "Passed!": tests existed, none executed, so this is
        // neither "0 tests found" nor silence. The elapsed text is not asserted (it has its own tests).
        var fixture = LoadFixture("dotnet_test_skipped_only.txt");

        var result = _sut.Apply(fixture, exitCode: 0);

        result.Should().MatchRegex(@"^✓ dotnet test: 0 passed, 2 skipped \(1 project, [^)]+\) · 0 build warnings\n$")
            .And.NotContain("0 tests found");
    }

    [Fact]
    public void Apply_MultiProjectWithSkippedOnlyProject_CountsBothProjects()
    {
        // One project passes, the other skips everything: the skipped-only project still counts as a
        // project, and the passed total comes from the other one.
        var fixture = LoadFixture("dotnet_test_multiproject_skipped.txt");

        var result = _sut.Apply(fixture, exitCode: 0);

        result.Should().MatchRegex(@"^✓ dotnet test: 3 passed, 2 skipped \(2 projects, [^)]+\) · 0 build warnings\n$");
    }

    // The dotnet_test_logger_* and dotnet_test_list_tests* fixtures are real .NET 10.0.403 SDK runs of two
    // scratch xUnit 2.9.3 projects (Alpha: 4 passing, 1 skipped, and a fifth test that fails when
    // ALPHA_FAIL is set; Beta: 1 fact and a 2-row theory) under `--logger "console;verbosity=…"` or
    // `--list-tests`, with the machine path replaced by /test/project/root. Each is the child's stdout
    // followed by its stderr, which is the text dtk's own capture hands the filter: VSTest writes its
    // "Test Run Failed." header and the failing test's xUnit line to stderr, so a failed run's header
    // arrives after the counts it introduces. The one `_interleaved` fixture is the same failing run
    // with both streams merged in arrival order (`2>&1`, what `dtk pipe` reads).

    [Theory]
    [InlineData("dotnet_test_logger_normal_pass.txt")]
    [InlineData("dotnet_test_logger_detailed_pass.txt")]
    public void Apply_ConsoleLoggerPass_ReportsCounts(string fixture)
    {
        // Under the normal and detailed console loggers VSTest prints no "Passed!" line at all: the run's
        // result is the "Test Run Successful." block, so the counts must come from there, once.
        var result = _sut.Apply(LoadFixture(fixture), exitCode: 0);

        result.Should().MatchRegex(@"^✓ dotnet test: 4 passed, 1 skipped \(1 project, [^)]+\) · 0 build warnings\n$");
    }

    [Fact]
    public void Apply_DetailedLoggerFail_ReportsTrueCounts()
    {
        // The failing test's stack trace is the last thing before the "Test Run Failed." block, so the
        // failure parser must stop there instead of swallowing the block (which used to lose the counts).
        var result = _sut.Apply(LoadFixture("dotnet_test_logger_detailed_fail.txt"), exitCode: 1);

        result.Should().StartWith("FAILURES (1):\n  Alpha.Tests.AlphaTests.Divides [");
        LastLine(result).Should().StartWith("✗ dotnet test: 1 failed, 3 passed, 1 skipped (1 project, ");
    }

    [Fact]
    public void Apply_DetailedLoggerFailInArrivalOrder_ReportsTrueCounts()
    {
        // The same run with stdout and stderr merged in arrival order: the header comes before its counts.
        var result = _sut.Apply(LoadFixture("dotnet_test_logger_detailed_fail_interleaved.txt"), exitCode: 1);

        result.Should().StartWith("FAILURES (1):\n  Alpha.Tests.AlphaTests.Divides [");
        LastLine(result).Should().StartWith("✗ dotnet test: 1 failed, 3 passed, 1 skipped (1 project, ");
    }

    [Fact]
    public void Apply_DetailedLoggerFailInTwoProjects_CountsEachProjectOnce()
    {
        // Parallel projects interleave their output: Beta's passing block lands between Alpha's xUnit
        // lines and Alpha's own result lines, and Alpha's counts precede its "Test Run Failed." header.
        var result = _sut.Apply(LoadFixture("dotnet_test_logger_detailed_fail_multiproject.txt"), exitCode: 1);

        result.Should().Contain("Alpha.Tests.AlphaTests.Divides [");
        LastLine(result).Should().StartWith("✗ dotnet test: 1 failed, 6 passed, 1 skipped (2 projects, ");
    }

    [Theory]
    [InlineData("dotnet_test_logger_normal_terminal_logger.txt")]
    [InlineData("dotnet_test_logger_minimal_terminal_logger.txt")]
    public void Apply_TerminalLoggerAlongsideAssemblySummaries_CountsEachTestOnce(string fixture)
    {
        // `--tl:on` with an explicit console logger prints each assembly's own summary (a "Test Run"
        // block, or a "Passed!" line) *and* the terminal logger's whole-run "Test summary:". They
        // describe the same 8 tests, so the whole-run totals stand in for the per-assembly ones. These
        // fixtures keep their escape sequences: the pipeline strips them before the filter.
        var result = _sut.Apply(AnsiStrip.Strip(LoadFixture(fixture)), exitCode: 0);

        result.Should().MatchRegex(@"^✓ dotnet test: 7 passed, 1 skipped \(2 projects, [^)]+\)\n$");
    }

    [Fact]
    public void Apply_ListTests_PrintsNamesThenCount()
    {
        var result = _sut.Apply(LoadFixture("dotnet_test_list_tests.txt"), exitCode: 0);

        result.Should().Be(
            """
            Beta.Tests.BetaTests.Concatenates
            Beta.Tests.BetaTests.IsPositive(value: 1)
            Beta.Tests.BetaTests.IsPositive(value: 2)
            Alpha.Tests.AlphaTests.Adds
            Alpha.Tests.AlphaTests.Subtracts
            Alpha.Tests.AlphaTests.Multiplies
            Alpha.Tests.AlphaTests.Divides
            Alpha.Tests.AlphaTests.Persists
            ✓ dotnet test --list-tests: 8 tests (2 projects)

            """);
    }

    [Fact]
    public void Apply_ListTestsWithOneTest_UsesTheSingularForm()
    {
        var result = _sut.Apply(LoadFixture("dotnet_test_list_tests_single.txt"), exitCode: 0);

        result.Should().Be("Beta.Tests.BetaTests.Concatenates\n✓ dotnet test --list-tests: 1 test (1 project)\n");
    }

    [Fact]
    public void Apply_ListTestsWhereOneProjectMatchesNothing_StillListsTheOthersNames()
    {
        // Alpha's "No test matches the given testcase filter" line must not turn the listing of Beta's
        // three tests into a "0 tests found" warning.
        var result = _sut.Apply(LoadFixture("dotnet_test_list_tests_filtered.txt"), exitCode: 0);

        result.Should().Be(
            """
            Beta.Tests.BetaTests.Concatenates
            Beta.Tests.BetaTests.IsPositive(value: 1)
            Beta.Tests.BetaTests.IsPositive(value: 2)
            ✓ dotnet test --list-tests: 3 tests (2 projects)

            """);
    }

    [Theory]
    [InlineData("dotnet_test_logger_normal_pass.txt")]
    [InlineData("dotnet_test_logger_detailed_pass.txt")]
    public void Apply_ConsoleLoggerPass_ReadsTheTotalTime(string fixture)
    {
        // "Total time: 0.4794 Seconds" is the only duration the block carries. Not parsing it would leave the
        // status line at "0.00s"; the digits are not asserted because their format has its own tests.
        var result = _sut.Apply(LoadFixture(fixture), exitCode: 0);

        result.Should().StartWith("✓ dotnet test: 4 passed").And.NotContain("0.00s");
    }

    [Fact]
    public void Apply_ConsoleLoggerCountLinesWithoutRunHeader_AreNotCounted()
    {
        // A test's own output can print a line shaped like a count; without a "Test Run …" header above
        // or below it, it is not a run summary and must not be added to the real one.
        const string input =
            "     Passed: 3\n" +
            "Passed!  - Failed: 0, Passed: 2, Skipped: 0, Total: 2, Duration: 10 ms - T.dll\n";

        _sut.Apply(input, exitCode: 0).Should().StartWith("✓ dotnet test: 2 passed (1 project, ");
    }

    [Fact]
    public void Apply_IndentedLineWithoutListHeader_IsNotAListedTest()
    {
        const string input =
            "    Some.Indented.Line\n" +
            "Passed!  - Failed: 0, Passed: 2, Skipped: 0, Total: 2, Duration: 10 ms - T.dll\n";

        _sut.Apply(input, exitCode: 0).Should().NotContain("Some.Indented.Line").And.NotContain("--list-tests");
    }

    private const string QuotedDiagnostic = "Program.cs(3,5): error CS0103: The name 'x' does not exist in the current context";
    private const string AssertEqualFailureMessage = "Assert.Equal() Failure: Values differ";
    private const string MtpStdoutLine = "  Telemetry";

    private static string LastLine(string output) => output.TrimEnd('\n').Split('\n')[^1];

    // The dotnet_test_mtp_* fixtures are real .NET 10 SDK runs of MSTest 4.0.2 projects (the xunit3 ones:
    // xunit.v3.mtp-v2 4.0.2) under Microsoft.Testing.Platform ("test": {"runner": "Microsoft.Testing.Platform"}
    // in global.json), with the machine path replaced by /test/project/root.

    [Fact]
    public void Apply_MtpAllPassFixture_ReportsPassedAndSkipped()
    {
        var fixture = LoadFixture("dotnet_test_mtp_all_pass.txt");

        _sut.Apply(fixture, exitCode: 0).Should().MatchRegex(
            @"^✓ dotnet test: 3 passed, 1 skipped \(1 project, [^)]+\) · 3 build warnings \(MSTEST0032×3\)\n$");
    }

    [Fact]
    public void Apply_MtpFailuresFixture_ReportsTheFailureOnceWithTheUserSourceFrame()
    {
        // MTP prints the assertion message twice (before and after the "from <assembly>" line), and
        // its first stack frames are MSTest's own, with deterministic "/_/" source paths that exist on
        // no machine. The report keeps one copy of the message and the first frame in user code.
        var fixture = LoadFixture("dotnet_test_mtp_failures.txt");

        var result = _sut.Apply(fixture, exitCode: 2);

        result.Should().Be(
            """
            FAILURES (1):
              Parse_Negative_ReturnsValue [14ms]
                Assert.AreEqual failed. Expected:<-1>. Actual:<1>. 'expected' expression: 'expected', 'actual' expression: 'actual'.
                at Beta.Tests/Test1.cs:line 14
            ✗ dotnet test: 1 failed, 2 passed (1 project, 0.33s)

            """);
    }

    [Fact]
    public void Apply_XunitV3UnderMtp_KeepsTheFailureMessage()
    {
        // Real xunit.v3.mtp-v2 4.0.2 run. Unlike MSTest, xUnit v3 prints "from <assembly>" BEFORE the message
        // and prints the message once: the report used to show a blank line for every failure. The nested
        // exception's message carries xUnit's own wrapper type, kept as printed; its "----- Inner Stack Trace
        // -----" line belongs to the stack trace, not the message. With three failures, each message has 1500
        // characters, and the long one fits whole.
        var fixture = LoadFixture("dotnet_test_mtp_xunit3_failures.txt");

        var result = _sut.Apply(fixture, exitCode: 2);

        result.Should().Be(
            """
            FAILURES (3):
              XV3.DiffTests.FailCollections [20ms]
                Assert.Equal() Failure: Collections differ at pos 0 — Expected: [1, 2, 3], Actual: [9, 2, 3]
                at XV3/Tests.cs:line 29
              XV3.NestedTests.FailNestedException [11ms]
                Xunit.MicrosoftTestingPlatform.XunitException: System.InvalidOperationException : An error occurred while saving the entity changes while processing the order pipeline for customer 12345 in region eu-west; see the inner exception for details about the operation that was attempted, the retry policy that was applied, and the transaction that was rolled back before the failure surfaced to the caller of the repository ---- System.ArgumentException : THE-INNER-CAUSE
                at XV3/Tests.cs:line 14
              XV3.DiffTests.FailStrings [2ms]
                Assert.Equal() Failure: Strings differ at pos 9 — Expected: "hello world", Actual: "hello wordl"
                at XV3/Tests.cs:line 32
            ✗ dotnet test: 3 failed, 1 passed (1 project, 0.51s)

            """);
    }

    [Fact]
    public void Apply_XunitV3TimeoutUnderMtp_EndsTheMessageBeforeTheTraceMarkerAndCapturedOutput()
    {
        // Real xunit.v3.mtp-v2 4.0.2 run. A [Fact(Timeout = 200)] test that hangs fails with no stack frame
        // at all: MTP prints the message, "--- End of stack trace from previous location ---", then the test's
        // captured "Standard output" and "Error output" sections inside the same failure block. None of that
        // is the message, and with no frame there is no source reference.
        var fixture = LoadFixture("dotnet_test_mtp_xunit3_timeout.txt");

        var result = _sut.Apply(fixture, exitCode: 2);

        result.Should().Be(
            """
            FAILURES (2):
              XV3.TimeoutTests.FailsWithPlainMessage [9ms]
                plain message from the test
                at XV3/Tests.cs:line 14
              (canceled) XV3.TimeoutTests.Hangs [203ms]
                Xunit.MicrosoftTestingPlatform.XunitException: Test execution timed out after 200 milliseconds
            ✗ dotnet test: 2 failed, 1 passed (1 project, 0.71s)

            """);
    }

    [Fact]
    public void Apply_MtpMessageWithAFrameBeforeTheFromLine_KeepsEveryMessageLine()
    {
        // MSTest's shape (the message is already collected when "from" arrives) is read exactly as before:
        // a frame-shaped line inside the message block is skipped, it does not end the message. Only a
        // "from" line that precedes any message (xUnit v3) lets a stack frame end it.
        const string input = """
                             Running tests from /r/T/bin/Debug/net10.0/T.dll (net10.0|x64)
                             failed Some.Test (3ms)
                               Line one of the message
                                 at Some.Helper() in /r/T/Helper.cs:5
                               Line two of the message
                               from /r/T/bin/Debug/net10.0/T.dll (net10.0|x64)
                               Line one of the message
                                 at Some.Helper() in /r/T/Helper.cs:5
                             /r/T/bin/Debug/net10.0/T.dll (net10.0|x64) failed with 1 error(s) (20ms)
                             Exit code: 2

                             Test run summary: Failed!
                               total: 1
                               failed: 1
                               succeeded: 0
                               skipped: 0
                               duration: 40ms
                             """;

        var result = _sut.Apply(input, exitCode: 2);

        MessageLine(result).Should().Be("Line one of the message Line two of the message");
    }

    private static FilterContext FailOnEmpty { get; } = new()
    {
        Test = new TestOptions(Names: false, ShowOutput: false, FailOnEmpty: true)
    };

    [Fact]
    public void Apply_FailOnEmpty_VsTestNoMatch_ReportsFailureAndVerdict()
    {
        var fixture = LoadFixture("dotnet_test_zero.txt");

        var result = _sut.Apply(fixture, exitCode: 0, FailOnEmpty);

        result.Output.Should().EndWith(
            "\u2717 dotnet test: no test matched filter FullyQualifiedName~NonExistentTest (DotnetTokenKiller.Domain.Tests.dll) \u2014 --fail-on-empty\n");
        result.NoTestsMatched.Should().BeTrue();
    }

    [Fact]
    public void Apply_FailOnEmpty_MtpZero_ReportsFailure()
    {
        var fixture = LoadFixture("dotnet_test_mtp_zero.txt");

        var result = _sut.Apply(fixture, exitCode: 8, FailOnEmpty);

        result.Output.Should().Be("\u2717 dotnet test: no test found (Alpha.Tests.dll) \u2014 --fail-on-empty\n");
        result.NoTestsMatched.Should().BeTrue();
    }

    [Fact]
    public void Apply_NoFlag_StillReportsVerdict_KeepsWarning()
    {
        var fixture = LoadFixture("dotnet_test_zero.txt");

        var result = _sut.Apply(fixture, exitCode: 0, FilterContext.Unknown);

        result.Output.Should().StartWith("\u26a0 dotnet test: no test matched filter").And.NotContain("--fail-on-empty");
        result.NoTestsMatched.Should().BeTrue();
    }

    [Theory]
    [InlineData("dotnet_test_skipped_only.txt", 0)]
    [InlineData("dotnet_test_mtp_all_skipped.txt", 8)]
    public void Apply_FailOnEmpty_AllSkipped_IsNotEmpty(string name, int exitCode)
    {
        // Tests matched and were skipped. Real MTP (MSTest 4.0.2, every test [Ignore]) exits 8 with its
        // "Zero tests ran" verdict even so; dtk keeps whatever it printed for the run before the flag existed.
        var fixture = LoadFixture(name);

        var withFlag = _sut.Apply(fixture, exitCode, FailOnEmpty);

        withFlag.NoTestsMatched.Should().BeFalse();
        withFlag.Output.Should().Be(_sut.Apply(fixture, exitCode)).And.NotContain("--fail-on-empty");
    }

    [Fact]
    public void Apply_MtpAllSkipped_ReportsSkippedLine()
    {
        // Real MTP exits 8 ("Zero tests ran") for a session whose only test is [Ignore]d: the test was found.
        var fixture = LoadFixture("dotnet_test_mtp_all_skipped.txt");

        var result = _sut.Apply(fixture, exitCode: 8, FailOnEmpty);

        result.Output.Should().Be("\u26a0 dotnet test: 0 passed, 1 skipped (1 project, 0.30s) \u00b7 no test ran (exit 8)\n");
        result.NoTestsMatched.Should().BeFalse();
        _sut.Apply(fixture, exitCode: 8, FilterContext.Unknown).Output.Should().Be(result.Output);
    }

    [Fact]
    public void Apply_TwoArguments_IsTheThreeArgumentOneWithAnUnknownContext()
    {
        var fixture = LoadFixture("dotnet_test_zero.txt");

        _sut.Apply(fixture, exitCode: 0).Should().Be(_sut.Apply(fixture, 0, FilterContext.Unknown).Output);
    }

    [Fact]
    public void Apply_MtpZeroTestsFixture_ReportsZeroTestsFound()
    {
        // MTP exits 8 when zero tests ran; its "Zero tests ran" verdict is what makes that exit
        // code a "nothing matched" warning rather than a blank report.
        var fixture = LoadFixture("dotnet_test_mtp_zero.txt");

        _sut.Apply(fixture, exitCode: 8).Should().Be("⚠ dotnet test: no test found (Alpha.Tests.dll)\n");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(-1)]
    public void Apply_MtpZeroTestsFixture_OtherNonZeroExit_BlankForRawTailFallback(int exitCode)
    {
        // Only exit 8 means "zero tests ran"; any other failing exit is something else going wrong, so
        // the "Zero tests ran" verdict must not turn it into a harmless-looking warning.
        var fixture = LoadFixture("dotnet_test_mtp_zero.txt");

        _sut.Apply(fixture, exitCode).Should().BeEmpty();
    }

    [Fact]
    public void Apply_MtpMultiProjectFixture_CountsBothAssembliesFromTheSingleSummary()
    {
        // One "Test run summary:" block covers the whole run; the project count comes from the
        // "Running tests from" lines, and the per-assembly lines inside the block are not failures.
        var fixture = LoadFixture("dotnet_test_mtp_multiproject.txt");

        var result = _sut.Apply(fixture, exitCode: 2);

        result.Should().Be(
            """
            FAILURES (1):
              Parse_Negative_ReturnsValue [13ms]
                Assert.AreEqual failed. Expected:<-1>. Actual:<1>. 'expected' expression: 'expected', 'actual' expression: 'actual'.
                at Beta.Tests/Test1.cs:line 14
            ✗ dotnet test: 1 failed, 5 passed, 1 skipped (2 projects, 0.34s)

            """);
    }

    [Fact]
    public void Apply_MtpPartialZeroTests_NonZeroExitWithoutFailures_IsBlank()
    {
        // Real shape (trimmed): one assembly ran zero tests, the other passed, and MTP exits 8 with a
        // "Failed!" verdict. No failure to report and a non-zero exit: blank, so the pipeline's
        // raw-tail fallback shows what happened instead of a clean-looking pass line.
        const string raw = """
                           Running tests from /r/Beta.Tests/bin/Debug/net10.0/Beta.Tests.dll (net10.0|x64)
                           Running tests from /r/Alpha.Tests/bin/Debug/net10.0/Alpha.Tests.dll (net10.0|x64)
                           /r/Beta.Tests/bin/Debug/net10.0/Beta.Tests.dll (net10.0|x64) Zero tests ran (160ms)
                           /r/Alpha.Tests/bin/Debug/net10.0/Alpha.Tests.dll (net10.0|x64) passed (176ms)

                           Test run summary: Failed!
                             /r/Beta.Tests/bin/Debug/net10.0/Beta.Tests.dll (net10.0|x64) Zero tests ran (160ms)
                             /r/Alpha.Tests/bin/Debug/net10.0/Alpha.Tests.dll (net10.0|x64) passed (176ms)

                             error: 1

                             total: 4
                             failed: 0
                             succeeded: 3
                             skipped: 1
                             duration: 342ms
                           """;

        _sut.Apply(raw, exitCode: 8).Should().BeEmpty();
    }

    [Theory]
    [InlineData("320ms", "0.32s")]
    [InlineData("4s 250ms", "4.25s")]
    [InlineData("1m 02s 500ms", "1m03s")]
    public void Apply_MtpSummaryBlock_ParsesDuration(string duration, string expectedElapsed)
    {
        var raw = "Test run summary: Passed!\n  total: 2\n  failed: 0\n  succeeded: 2\n  skipped: 0\n"
                  + $"  duration: {duration}\n";

        _sut.Apply(raw, exitCode: 0).Should().Be($"✓ dotnet test: 2 passed (1 project, {expectedElapsed})\n");
    }

    [Fact]
    public void Apply_MtpFailedDataRow_KeepsTheWholeDisplayName()
    {
        // A data-driven test's display name carries its arguments, spaces included.
        const string raw = """
                           failed Add (1, 2) (3ms)
                             Assert.AreEqual failed. Expected:<4>. Actual:<3>.
                           Test run summary: Failed!
                             total: 1
                             failed: 1
                             succeeded: 0
                             skipped: 0
                             duration: 100ms
                           """;

        _sut.Apply(raw, exitCode: 2).Should().Contain("  Add (1, 2) [3ms]\n");
    }

    private static string LoadFixture(string resourceName)
    {
        var assembly = typeof(DotnetTestFilterTests).Assembly;
        var fullName = assembly.GetManifestResourceNames()
            .First(n => n.EndsWith(resourceName, StringComparison.OrdinalIgnoreCase));
        using var stream = assembly.GetManifestResourceStream(fullName)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void Apply_MultiProjectPartialMatch_ReportsPassedCount()
    {
        // Regression: in a multi-project run, a per-assembly "No test matches" line must not
        // discard another assembly's real results. Ground truth for this fixture is 1 passed.
        var fixture = LoadFixture("dotnet_test_multiproject_partial_match.txt");

        var result = _sut.Apply(fixture, exitCode: 0);

        result.Should().Be("✓ dotnet test: 1 passed (1 project, 0.05s) · 0 build warnings\n");
    }

    [Fact]
    public Task Apply_MultiProjectPartialMatch_MatchesSnapshot()
    {
        var fixture = LoadFixture("dotnet_test_multiproject_partial_match.txt");
        var result = _sut.Apply(fixture, exitCode: 0);
        return Verify(result);
    }

    [Fact]
    public void Apply_NoTestsLineWithPassedSummary_PrefersPassedCount()
    {
        // Kills the mutant that drops `noTestEvidence` from the guard: a passing summary alongside a
        // no-match line must report the pass.
        const string input =
            "No test matches the given testcase filter `X` in /test/project/root/tests/A.Tests.dll\n" +
            "Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 10 ms - A.Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("✓ dotnet test: 3 passed (1 project, 0.01s)\n");
    }

    [Fact]
    public void Apply_NoTestsLineWithSkippedSummary_ReportsSkipped()
    {
        // Regression for the invariant: a skipped-only run alongside an unrelated no-match line must
        // still report the skipped count via the skipped-only branch, not "0 tests found".
        const string input =
            "No test matches the given testcase filter `X` in /test/project/root/tests/A.Tests.dll\n" +
            "Passed!  - Failed:     0, Passed:     0, Skipped:     4, Total:     4, Duration: 10 ms - A.Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Contain("4 skipped").And.NotContain("0 tests found");
    }

    [Fact]
    public void Apply_NoTestsLineOnly_NamesFilterAndAssembly()
    {
        // Kills the mutant that drops `state.ZeroTestsFound` from the disjunction: with no summary at
        // all, ProjectCount is 0, so only ZeroTestsFound can produce the verdict.
        const string input =
            "No test matches the given testcase filter `X` in /test/project/root/tests/A.Tests.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("⚠ dotnet test: no test matched filter X (A.Tests.dll)\n");
    }

    [Fact]
    public void Apply_ZeroExitWithFailedSummary_ReportsTheFailuresNotZeroTests()
    {
        // A "Failed!" summary on exit 0 carries TotalFailed > 0, so the failure branch of FormatOutput
        // returns before FormatZeroTests is reached; that method's `TotalFailed: 0` clause stays as a
        // guard. The report is the failed run's, under the warning glyph.
        const string input = "Failed!  - Failed: 2, Passed: 0, Skipped: 0, Total: 2, Duration: 10 ms - T.dll";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().Be("FAILURES (2):\n⚠ dotnet test: 2 failed, 0 passed (1 project, 0.01s)\n");
    }

    [Theory]
    [InlineData("dotnet_test_failures.txt", 1, "⚠ dotnet test: 2 failed, 41 passed (1 project, 0.23s)")]
    [InlineData("dotnet_test_mtp_failures.txt", 2, "⚠ dotnet test: 1 failed, 2 passed (1 project, 0.33s)")]
    [InlineData("dotnet_test_mtp_xunit3_failures.txt", 2, "⚠ dotnet test: 3 failed, 1 passed (1 project, 0.51s)")]
    public void Apply_ZeroExitOverAFailedSummary_ListsTheFailuresUnderAWarning(string fixtureName,
        int failingExitCode, string statusLine)
    {
        var fixture = LoadFixture(fixtureName);

        var result = _sut.Apply(fixture, exitCode: 0);

        LastLine(result).Should().Be(statusLine);
        result.Should().Be(WithWarningGlyph(_sut.Apply(fixture, failingExitCode)));
    }

    [Fact]
    public void Apply_ZeroExitOverAFailedSummary_KeepsTheBuildFailureOfAFailedRun()
    {
        var fixture = LoadFixture("dotnet_test_compile_errors_mixed.txt");

        var result = _sut.Apply(fixture, exitCode: 0);

        result.Should().Be(WithWarningGlyph(_sut.Apply(fixture, exitCode: 1)));
        LastLine(result).Should().MatchRegex(
            @"^⚠ dotnet test: 1 failed, 2 passed · 1 project did not build \(34 errors\) \(1 project, [^)]+\) · 1 build warning \(CS0219\)$");
    }

    private static string WithWarningGlyph(string failedReport)
    {
        var lastLineStart = failedReport.TrimEnd('\n').LastIndexOf('\n') + 1;
        failedReport[lastLineStart].Should().Be('✗', "the failed run's status line starts with the failure glyph");
        return $"{failedReport.AsSpan(0, lastLineStart)}⚠{failedReport.AsSpan(lastLineStart + 1)}";
    }

    private static FilterContext NoExitCode { get; } = new() { ExitCodeGiven = false };

    [Fact]
    public void Apply_ExitCodeNotGiven_CompileErrorsBesideAPassingProject_WarnsThatAProjectDidNotBuild()
    {
        var fixture = LoadFixture("dotnet_test_compile_errors_mixed_passing.txt");

        var result = _sut.Apply(fixture, exitCode: 0, NoExitCode).Output;

        result.Should().Be(WithWarningGlyph(_sut.Apply(fixture, exitCode: 1)));
        result.Should().Contain("Broken.Tests/ConversionTests.cs (9 errors)");
        result.Should().NotContain("FAILURES");
        LastLine(result).Should().MatchRegex(
            @"^⚠ dotnet test: 0 failed, 3 passed · 1 project did not build \(34 errors\) \(1 project, [^)]+\) · 1 build warning \(CS0219\)$");
    }

    [Fact]
    public void Apply_KnownZeroExit_CompileErrorsBesideAPassingProject_IsTodaysPassingLine()
    {
        var result = _sut.Apply(LoadFixture("dotnet_test_compile_errors_mixed_passing.txt"), exitCode: 0);

        LastLine(result).Should().MatchRegex(
            @"^✓ dotnet test: 3 passed \(1 project, [^)]+\) · 1 build warning \(CS0219\)$");
    }

    [Fact]
    public void Apply_ExitCodeNotGiven_CompileErrorsAlone_WarnsInsteadOfReturningNothing()
    {
        var result = _sut.Apply(LoadFixture("dotnet_test_compile_errors.txt"), exitCode: 0, NoExitCode).Output;

        LastLine(result).Should().Be("⚠ dotnet test: 1 project did not build (34 errors) · 1 build warning (CS0219)");
    }

    [Fact]
    public void Apply_ExitCodeNotGiven_FailureHeadersWithoutASummary_AreReported()
    {
        var result = _sut.Apply("  Failed MyTests.T1 [5 ms]\n  Error Message:\n   boom\n", exitCode: 0, NoExitCode).Output;

        result.Should().Be("FAILURES (1):\n  MyTests.T1 [5 ms]\n    boom\n⚠ dotnet test: 1 failed, 0 passed\n");
    }

    [Theory]
    [InlineData("dotnet_test_all_pass.txt")]
    [InlineData("dotnet_test_pass_with_warnings.txt")]
    [InlineData("dotnet_test_mtp_all_pass.txt")]
    [InlineData("dotnet_test_zero.txt")]
    [InlineData("dotnet_test_list_tests.txt")]
    public void Apply_ExitCodeNotGiven_NothingFailed_IsTodaysOutput(string fixtureName)
    {
        var fixture = LoadFixture(fixtureName);

        _sut.Apply(fixture, exitCode: 0, NoExitCode).Should().Be(_sut.Apply(fixture, exitCode: 0, FilterContext.Unknown));
    }

    [Fact]
    public void Apply_ExitCodeNotGiven_TestTextShapedLikeADiagnostic_StaysPassed()
    {
        const string input =
            "/src/A.cs(1,1): error CS1002: ; expected\nPassed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 10 ms - T.dll (net10.0)\n";

        _sut.Apply(input, exitCode: 0, NoExitCode).Output.Should().Be("✓ dotnet test: 3 passed (1 project, 0.01s)\n");
    }

    [Fact]
    public void Apply_ExitCodeNotGiven_LocalizedFailingRun_KeepsTheLocalizedLine()
    {
        var result = _sut.Apply(LoadFixture("dotnet_test_localized_fr_fail.txt"), exitCode: 0, NoExitCode).Output;

        LastLine(result).Should().Be(
            "⚠ dotnet test: output is localized (fr) — run it through dtk dotnet test, or set DOTNET_CLI_UI_LANGUAGE=en");
    }

    private static FilterContext FailOnEmptyNoExitCode { get; } = FailOnEmpty with { ExitCodeGiven = false };

    [Theory]
    [InlineData("dotnet_test_compile_errors.txt",
        "✗ dotnet test: 1 project did not build (34 errors) · 1 build warning (CS0219) — --fail-on-empty could not confirm a test ran (exit 8)")]
    [InlineData("dotnet_test_missing_project.txt",
        "✗ dotnet test: build failed (1 error) — --fail-on-empty could not confirm a test ran (exit 8)")]
    public void Apply_ExitCodeNotGiven_FailOnEmpty_BuildFailedAndNoTestRan_FailsClosed(string fixtureName,
        string statusLine)
    {
        var fixture = LoadFixture(fixtureName);

        var result = _sut.Apply(fixture, exitCode: 0, FailOnEmptyNoExitCode);

        result.NoTestsMatched.Should().BeTrue();
        LastLine(result.Output).Should().Be(statusLine);
        var withoutFlag = _sut.Apply(fixture, exitCode: 0, NoExitCode).Output;
        BodyOf(result.Output).Should().Be(BodyOf(withoutFlag)).And.NotBeEmpty("the build errors are the reason");
    }

    [Theory]
    [InlineData("dotnet_test_compile_errors.txt", "⚠ dotnet test: 1 project did not build (34 errors) · 1 build warning (CS0219)")]
    [InlineData("dotnet_test_missing_project.txt", "⚠ dotnet test: build failed (1 error)")]
    public void Apply_ExitCodeNotGiven_BuildFailedAndNoTestRan_WithoutFailOnEmpty_StaysAWarning(string fixtureName,
        string statusLine)
    {
        var result = _sut.Apply(LoadFixture(fixtureName), exitCode: 0, NoExitCode);

        result.NoTestsMatched.Should().BeFalse();
        LastLine(result.Output).Should().Be(statusLine);
    }

    [Theory]
    [InlineData("dotnet_test_compile_errors_mixed_passing.txt")]
    [InlineData(null)]
    public void Apply_ExitCodeNotGiven_FailOnEmpty_ATestRan_IsNotEmpty(string? fixtureName)
    {
        // Another project's passing summary, or a parsed failure header alone ("1 failed, 0 passed"): a test ran.
        var input = fixtureName is null ? "  Failed MyTests.T1 [5 ms]\n  Error Message:\n   boom\n" : LoadFixture(fixtureName);

        var result = _sut.Apply(input, exitCode: 0, FailOnEmptyNoExitCode);

        result.NoTestsMatched.Should().BeFalse();
        result.Output.Should().Be(_sut.Apply(input, exitCode: 0, NoExitCode).Output);
    }

    private static string BodyOf(string report) => report[..(report.TrimEnd('\n').LastIndexOf('\n') + 1)];

    /// <summary>
    /// Hand-written from the shapes of the real fixtures: logs whose run-level verdict is not a pass although they
    /// declare no failed test. <c>Test run summary: Failed!</c> and <c>Test Run Failed.</c> are spelled as real
    /// fixtures spell them; <c>Aborted</c>, <c>Test Run Aborted.</c> and <c>The active test run was aborted</c>
    /// appear in no fixture.
    /// </summary>
    private static readonly Dictionary<string, string> RunVerdictNotAPass = new()
    {
        ["mtp-failed-with-error"] = """
                                    Running tests from /test/project/root/A/bin/Debug/net10.0/A.dll (net10.0|x64)
                                    Running tests from /test/project/root/B/bin/Debug/net10.0/B.dll (net10.0|x64)
                                    /test/project/root/A/bin/Debug/net10.0/A.dll (net10.0|x64) passed (142ms)
                                    /test/project/root/B/bin/Debug/net10.0/B.dll (net10.0|x64) failed (150ms)
                                    Exit code: 7

                                    Test run summary: Failed!
                                      error: 1

                                      total: 5
                                      failed: 0
                                      succeeded: 5
                                      skipped: 0
                                      duration: 304ms
                                    Test run completed with non-success exit code: 7 (see: https://aka.ms/testingplatform/exitcodes)

                                    """,
        ["mtp-aborted"] = """
                          Running tests from /test/project/root/A/bin/Debug/net10.0/A.dll (net10.0|x64)
                          /test/project/root/A/bin/Debug/net10.0/A.dll (net10.0|x64) failed (150ms)
                          Exit code: 3

                          Test run summary: Aborted
                            total: 3
                            failed: 0
                            succeeded: 3
                            skipped: 0
                            duration: 304ms
                          Test run completed with non-success exit code: 3 (see: https://aka.ms/testingplatform/exitcodes)

                          """,
        ["vstest-run-failed"] = """
                                Test run for /test/project/root/Alpha.Tests/bin/Debug/net10.0/Alpha.Tests.dll (.NETCoreApp,Version=v10.0)
                                A total of 1 test files matched the specified pattern.
                                [xUnit.net 00:00:00.50]     [FATAL ERROR] System.InvalidOperationException
                                  Passed Alpha.Tests.AlphaTests.Multiplies [4 ms]
                                  Passed Alpha.Tests.AlphaTests.Adds [< 1 ms]

                                Total tests: 2
                                     Passed: 2
                                 Total time: 0.4829 Seconds
                                Test Run Failed.

                                """,
        ["vstest-run-aborted"] = """
                                 Test run for /test/project/root/Alpha.Tests/bin/Debug/net10.0/Alpha.Tests.dll (.NETCoreApp,Version=v10.0)
                                 Test run for /test/project/root/Beta.Tests/bin/Debug/net10.0/Beta.Tests.dll (.NETCoreApp,Version=v10.0)

                                 Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 10 ms - Alpha.Tests.dll (net10.0)
                                 Test Run Aborted.

                                 """,
        ["active-test-run-aborted"] = """
                                      Test run for /test/project/root/Alpha.Tests/bin/Debug/net10.0/Alpha.Tests.dll (.NETCoreApp,Version=v10.0)
                                      Test run for /test/project/root/Beta.Tests/bin/Debug/net10.0/Beta.Tests.dll (.NETCoreApp,Version=v10.0)
                                      The active test run was aborted. Reason: Test host process crashed : Stack overflow.

                                      Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 10 ms - Alpha.Tests.dll (net10.0)

                                      """
    };

    [Theory]
    [InlineData("mtp-failed-with-error")]
    [InlineData("mtp-aborted")]
    [InlineData("vstest-run-failed")]
    [InlineData("vstest-run-aborted")]
    [InlineData("active-test-run-aborted")]
    public void Apply_ExitCodeNotGiven_RunVerdictNotAPass_LeavesItToTheRawTail(string probe)
    {
        var result = _sut.Apply(RunVerdictNotAPass[probe], exitCode: 0, NoExitCode);

        result.Should().Be(new FilterResult(string.Empty));
    }

    [Theory]
    [InlineData("mtp-failed-with-error", "✓ dotnet test: 5 passed (2 projects, 0.30s)\n")]
    [InlineData("mtp-aborted", "✓ dotnet test: 3 passed (1 project, 0.30s)\n")]
    [InlineData("vstest-run-failed", "✓ dotnet test: 2 passed (1 project, 0.48s)\n")]
    [InlineData("vstest-run-aborted", "✓ dotnet test: 3 passed (1 project, 0.01s)\n")]
    [InlineData("active-test-run-aborted", "✓ dotnet test: 3 passed (1 project, 0.01s)\n")]
    public void Apply_KnownZeroExit_RunVerdictNotAPass_IsTodaysPassingLine(string probe, string expected)
    {
        _sut.Apply(RunVerdictNotAPass[probe], exitCode: 0).Should().Be(expected);
    }

    [Fact]
    public void Apply_ExitCodeNotGiven_StrayUndatedMtpFailedLine_IsNotAFailure()
    {
        var fixture = LoadFixture("dotnet_test_all_pass.txt");

        var result = _sut.Apply("failed to pull image registry/x, retrying\n" + fixture, exitCode: 0, NoExitCode);

        result.Should().Be(_sut.Apply(fixture, exitCode: 0, NoExitCode));
    }

    [Theory]
    [InlineData("dotnet_test_mtp_failures.txt")]
    [InlineData("dotnet_test_mtp_xunit3_failures.txt")]
    public void Apply_ExitCodeNotGiven_RealMtpFailures_StayReported(string fixtureName)
    {
        var fixture = LoadFixture(fixtureName);

        _sut.Apply(fixture, exitCode: 0, NoExitCode).Output.Should().Be(WithWarningGlyph(_sut.Apply(fixture, 2)));
    }

    private const string VsTestFailureBesideAPassedSummary =
        "  Failed MyTests.T1 [5 ms]\n  Error Message:\n   boom\nPassed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 10 ms - T.dll (net10.0)\n";

    [Fact]
    public void Apply_ExitCodeNotGiven_VsTestFailureHeaderBesideAPassedSummary_IsAFailure()
    {
        _sut.Apply(VsTestFailureBesideAPassedSummary, exitCode: 0, NoExitCode).Output.Should().Be(
            "FAILURES (1):\n  MyTests.T1 [5 ms]\n    boom\n⚠ dotnet test: 1 failed, 3 passed (1 project, 0.01s)\n");
    }

    [Fact]
    public void Apply_KnownZeroExit_VsTestFailureHeaderBesideAPassedSummary_StaysPassed()
    {
        _sut.Apply(VsTestFailureBesideAPassedSummary, exitCode: 0).Should().Be(
            "✓ dotnet test: 3 passed (1 project, 0.01s)\n");
    }

    [Fact]
    public void Apply_ZeroExitNoMatchLineWithParsedFailureHeaderAndNoSummary_ReturnsEmpty()
    {
        // Kills the `Failures.Count == 0` clause of noTestEvidence: a parsed failure header gives
        // Failures.Count > 0, so noTestEvidence is false and the guard cannot fire. With no summary
        // line, ProjectCount stays 0 too, so FormatOutput falls through to the ProjectCount == 0
        // branch and returns empty — this pins that (odd but pre-existing) fallthrough, not a fix.
        const string input =
            "No test is available in /test/project/root/tests/A.Tests.dll\n" +
            "  Failed MyTests.T1 [5 ms]";

        var result = _sut.Apply(input, exitCode: 0);

        result.Should().BeEmpty();
    }

    [Fact]
    public void Apply_CompileErrors_RendersGroupedErrorsAndTotal()
    {
        // A test project that does not compile (the TDD red step): `dotnet test` prints the compiler's
        // diagnostics and restore noise, no test summary, and no "Build FAILED." tally.
        var fixture = LoadFixture("dotnet_test_compile_errors.txt");

        var result = _sut.Apply(fixture, exitCode: 1);

        result.Should().NotContain("/test/project/root");
        result.Should().NotContain(" -> ");
        result.Should().NotContain("Determining projects");
        result.Should().Contain("Broken.Tests/ConversionTests.cs (9 errors)");
        result.Should().NotContain("Top codes", "every one of the 34 errors is listed, repeats grouped on one line");
        result.Should().Contain("1 warning not shown (dtk log)");
        result.Should().EndWith("\n✗ dotnet test: 1 project did not build (34 errors) · 1 build warning (CS0219)\n");
        LastLine(result).Should().Be("✗ dotnet test: 1 project did not build (34 errors) · 1 build warning (CS0219)");
    }

    [Fact]
    public Task Apply_CompileErrors_MatchesSnapshot()
    {
        var fixture = LoadFixture("dotnet_test_compile_errors.txt");
        var result = _sut.Apply(fixture, exitCode: 1);
        return Verify(result);
    }

    [Fact]
    public void Apply_CompileErrorsWithTestResults_ShowsBoth()
    {
        // One project of the solution does not compile, another runs and has a failing test.
        var fixture = LoadFixture("dotnet_test_compile_errors_mixed.txt");

        var result = _sut.Apply(fixture, exitCode: 1);

        result.Should().NotContain("/test/project/root");
        result.Should().NotContain(" -> ");
        result.Should().Contain("Broken.Tests/ConversionTests.cs (9 errors)");
        result.Should().Contain("FAILURES (1):");
        result.Should().Contain("Gamma.Tests.GammaTests.Divides");
        result.IndexOf("(9 errors)", StringComparison.Ordinal)
            .Should().BeLessThan(result.IndexOf("FAILURES (1):", StringComparison.Ordinal),
                "the compile errors come first, then the failing tests");
        LastLine(result).Should().MatchRegex(
            @"^✗ dotnet test: 1 failed, 2 passed · 1 project did not build \(34 errors\) \(1 project, [^)]+\) · 1 build warning \(CS0219\)$");
    }

    [Fact]
    public Task Apply_CompileErrorsWithTestResults_MatchesSnapshot()
    {
        var fixture = LoadFixture("dotnet_test_compile_errors_mixed.txt");
        var result = _sut.Apply(fixture, exitCode: 1);
        return Verify(result);
    }

    [Fact]
    public void Apply_CompileErrorsBesideAPassingProject_HasNoFailuresBlock()
    {
        // The common red step in a solution: the other test projects pass. Nothing failed, so there is
        // no "FAILURES (0):" block, but the status still counts the passed tests next to the build failure.
        var fixture = LoadFixture("dotnet_test_compile_errors_mixed_passing.txt");

        var result = _sut.Apply(fixture, exitCode: 1);

        result.Should().Contain("Broken.Tests/ConversionTests.cs (9 errors)");
        result.Should().NotContain("FAILURES");
        LastLine(result).Should().MatchRegex(
            @"^✗ dotnet test: 0 failed, 3 passed · 1 project did not build \(34 errors\) \(1 project, [^)]+\) · 1 build warning \(CS0219\)$");
    }

    [Fact]
    public void Apply_ErrorWithoutAProject_SaysBuildFailedNotZeroProjects()
    {
        // `dotnet test nothere.csproj`: MSBuild's own "MSB1009" names no project, so there is no project
        // to count and the status must not claim "0 projects did not build".
        var fixture = LoadFixture("dotnet_test_missing_project.txt");

        var result = _sut.Apply(fixture, exitCode: 1);

        result.Should().Contain("MSB1009: Project file does not exist. Switch: nothere.csproj");
        result.Should().NotContain("0 project");
        LastLine(result).Should().Be("✗ dotnet test: build failed (1 error)");
    }

    [Fact]
    public void Apply_DeclaredErrorNoPatternParsed_SaysNothingSoTheRawTailShows()
    {
        // MSBuild's "1 Error(s)" counts a diagnostic no pattern matched: a project path with a space defeats
        // the codeless-diagnostic pattern, and a restore error carries no line or column. A status line over
        // an empty body ("build failed (1 error)") would hide the cause, so the filter says nothing and the
        // pipeline prints the raw tail, where the NU1101 is.
        const string input = """
                             Determining projects to restore...
                             /home/u/My Proj/A.Tests.csproj : error NU1101: Unable to find package Missing.Pkg. No packages exist with this id in source(s): nuget.org
                               Failed to restore /home/u/My Proj/A.Tests.csproj (in 457 ms).

                             Build FAILED.

                             /home/u/My Proj/A.Tests.csproj : error NU1101: Unable to find package Missing.Pkg. No packages exist with this id in source(s): nuget.org
                                 0 Warning(s)
                                 1 Error(s)

                             Time Elapsed 00:00:00.99
                             """;

        _sut.Apply(input, exitCode: 1).Should().BeEmpty();
    }

    [Fact]
    public void Apply_FailureMessageNamingADiagnostic_IsNotACompileError()
    {
        // A failing test whose message quotes compiler output ("Program.cs(3,5): error CS0103: ...", as a
        // Roslyn-driven test does) is a test failure: a diagnostic only counts when MSBuild closed it with
        // its "[project.csproj]" suffix, and a quoted one has none.
        var fixture = LoadFixture("dotnet_test_failure_mentions_diagnostic.txt");

        var result = _sut.Apply(fixture, exitCode: 1);

        result.Should().Contain("FAILURES (1):");
        result.Should().Contain("error CS0103");
        result.Should().NotContain("did not build");
        result.Should().NotContain("build failed");
        LastLine(result).Should().MatchRegex(@"^✗ dotnet test: 1 failed, 2 passed \(1 project, [^)]+\)$");
    }

    [Fact]
    public void Apply_CompileErrorLandingInsideAFailureBlock_IsStillCounted()
    {
        // Projects build and run in parallel, so a project still compiling can print its diagnostic after
        // another project's failure began, before that project's summary. The real mixed run, with its
        // first error line moved there, must still count all 34 errors: position in the output does not
        // matter, a diagnostic closed by its [project.csproj] suffix is MSBuild's.
        var lines = LoadFixture("dotnet_test_compile_errors_mixed.txt").Split('\n').ToList();
        var moved = lines.Single(l => l.Contains("ConversionTests.cs(7,32): error CS0029", StringComparison.Ordinal));
        lines.Remove(moved);
        lines.Insert(lines.FindIndex(l => l.StartsWith("Failed!  - ", StringComparison.Ordinal)), moved);

        var result = _sut.Apply(string.Join('\n', lines), exitCode: 1);

        result.Should().Contain("Broken.Tests/ConversionTests.cs (9 errors)");
        LastLine(result).Should().MatchRegex(
            @"^✗ dotnet test: 1 failed, 2 passed · 1 project did not build \(34 errors\) \(1 project, [^)]+\) · 1 build warning \(CS0219\)$");
    }

    [Fact]
    public void Apply_FailureQuotedByTheDetailedLogger_IsNotACompileError()
    {
        // The normal and detailed console loggers repeat each failing message outside its block, behind
        // xUnit's "[xUnit.net hh:mm:ss.ff]" prefix. The real fixture with the message swapped for a quoted
        // diagnostic: no "[project.csproj]" suffix, so neither copy is MSBuild's.
        var fixture = LoadFixture("dotnet_test_logger_detailed_fail.txt");
        fixture.Should().Contain(AssertEqualFailureMessage);

        var result = _sut.Apply(fixture.Replace(AssertEqualFailureMessage, QuotedDiagnostic, StringComparison.Ordinal),
            exitCode: 1);

        result.Should().NotContain("did not build");
        result.Should().NotContain("build failed");
        result.Should().NotContain("[xUnit.net");
        LastLine(result).Should().MatchRegex(@"^✗ dotnet test: 1 failed, 3 passed, 1 skipped \(1 project, [^)]+\)$");
    }

    [Fact]
    public void Apply_DiagnosticWrittenToStdoutByAnMtpRun_IsNotACompileError()
    {
        // Microsoft.Testing.Platform prints the test app's "Standard output:" outside every failure block.
        // The real fixture with one of those lines swapped for a diagnostic-shaped one.
        var fixture = LoadFixture("dotnet_test_mtp_failures.txt");
        fixture.Should().Contain(MtpStdoutLine);

        var result = _sut.Apply(fixture.Replace(MtpStdoutLine, $"  {QuotedDiagnostic}", StringComparison.Ordinal),
            exitCode: 2);

        result.Should().NotContain("did not build");
        result.Should().NotContain("build failed");
        LastLine(result).Should().MatchRegex(@"^✗ dotnet test: 1 failed, 2 passed \(1 project, [^)]+\)$");
    }

    [Fact]
    public void Apply_CompileErrorsOnZeroExit_NeverReportABuildFailure()
    {
        // The exit code stays the verdict: diagnostic-shaped lines in a run that exited 0 are not a failure,
        // and with no summary there is nothing else to report.
        var fixture = LoadFixture("dotnet_test_compile_errors.txt");

        var result = _sut.Apply(fixture, exitCode: 0);

        result.Should().BeEmpty();
    }

    // The dotnet_test_*_with_warnings fixtures are real .NET 10.0.403 SDK runs (VSTest, xUnit 2.9.3) of a scratch
    // project with two CS0219 and one CS8602 in its tests; the failing one throws a NullReferenceException.

    private const string BuildWarningsOfTheFixtures = " · 3 build warnings (CS0219×2, CS8602)";
    private const string WarnProjectSuffix = "[/test/project/root/Warn.Tests/Warn.Tests.csproj]";

    /// <summary>A compiler warning as MSBuild prints it for the fixtures' project, each at a line of its own.</summary>
    /// <param name="code">The diagnostic code.</param>
    /// <param name="line">The line it is reported at.</param>
    private static string WarnLine(string code, int line) =>
        $"/test/project/root/Warn.Tests/WarnTests.cs({line},1): warning {code}: Synthetic {line}. {WarnProjectSuffix}";

    private static string WithLinesFirst(string fixture, params string[] lines) =>
        string.Join('\n', lines) + "\n" + fixture;

    [Fact]
    public void Apply_PassingRunWithBuildWarnings_AppendsTheCountAndTheTopCodes()
    {
        var fixture = LoadFixture("dotnet_test_pass_with_warnings.txt");

        var result = _sut.Apply(fixture, exitCode: 0);

        result.Should().MatchRegex(
            @"^✓ dotnet test: 2 passed \(1 project, [^)]+\) · 3 build warnings \(CS0219×2, CS8602\)\n$");
    }

    private const string BuiltLine = "  App.Tests -> /r/bin/App.Tests.dll\n";
    private const string PassedSummary =
        "Passed!  - Failed: 0, Passed: 3, Skipped: 0, Total: 3, Duration: 2 ms - App.Tests.dll\n";

    [Fact]
    public void Apply_PassingRunThatBuiltProjects_StatesZeroBuildWarnings()
    {
        var result = _sut.Apply(BuiltLine + PassedSummary, exitCode: 0);

        result.Should().MatchRegex(@"^✓ dotnet test: 3 passed \(1 project, [^)]+\) · 0 build warnings\n$");
    }

    [Fact]
    public void Apply_PassingRunDeclaringWarningsWithNoParsedLine_NeverClaimsZero()
    {
        var result = _sut.Apply(BuiltLine + "    2 Warning(s)\n" + PassedSummary, exitCode: 0);

        result.Should().EndWith(" · 2 build warnings\n").And.NotContain("0 build warnings");
    }

    [Fact]
    public void Apply_PassingRunWithoutProjectOutputLines_AddsNoBuildWarningCount()
    {
        var result = _sut.Apply(PassedSummary, exitCode: 0);

        result.Should().MatchRegex(@"^✓ dotnet test: 3 passed \(1 project, [^)]+\)\n$");
    }

    [Fact]
    public void Apply_FailingRunThatBuiltProjects_AddsNoZeroCount()
    {
        const string failed = "Failed!  - Failed: 1, Passed: 2, Skipped: 0, Total: 3, Duration: 2 ms - App.Tests.dll\n";

        var result = _sut.Apply(BuiltLine + failed, exitCode: 1);

        result.Should().NotContain("0 build warnings");
    }

    [Fact]
    public void Apply_ListTestsThatBuiltProjects_AddsNoZeroCount()
    {
        var result = _sut.Apply(BuiltLine + LoadFixture("dotnet_test_list_tests_single.txt"), exitCode: 0);

        result.Should().NotContain("0 build warnings");
    }

    [Fact]
    public void Apply_PassingRunWithBuildWarnings_StillCountsThem()
    {
        var result = _sut.Apply(LoadFixture("dotnet_test_pass_with_warnings.txt"), exitCode: 0);

        result.Should().EndWith(" · 3 build warnings (CS0219×2, CS8602)\n").And.NotContain("0 build warnings");
    }

    [Fact]
    public void Apply_FailingRunWithBuildWarnings_AppendsTheSuffixToTheStatusLine()
    {
        var fixture = LoadFixture("dotnet_test_failures_with_warnings.txt");

        var result = _sut.Apply(fixture, exitCode: 1);

        result.Should().StartWith("FAILURES (1):\n  Warn.Tests.WarnTests.Measures");
        LastLine(result).Should().StartWith("✗ dotnet test: 1 failed, 1 passed (1 project, ")
            .And.EndWith(BuildWarningsOfTheFixtures);
    }

    [Fact]
    public void Apply_MoreThanThreeWarningCodes_ListsThreeAndTrailsOff()
    {
        // The fixture's CS0219×2 and CS8602, plus three codes of one warning each: six warnings, five codes.
        // After CS0219×2, equal counts order by code: CA1863 and CS0168 fill the other two places, and CS8602
        // and IDE0051 are cut.
        var fixture = WithLinesFirst(LoadFixture("dotnet_test_pass_with_warnings.txt"),
            WarnLine("IDE0051", 31), WarnLine("CA1863", 32), WarnLine("CS0168", 33));

        var result = _sut.Apply(fixture, exitCode: 0);

        LastLine(result).Should().EndWith(" · 6 build warnings (CS0219×2, CA1863, CS0168, …)");
    }

    [Fact]
    public void Apply_SingleBuildWarning_UsesTheSingularAndNoCount()
    {
        var fixture = WithLinesFirst(LoadFixture("dotnet_test_all_pass.txt"), WarnLine("CS0219", 5));

        var result = _sut.Apply(fixture, exitCode: 0);

        LastLine(result).Should().EndWith(" · 1 build warning (CS0219)");
    }

    [Fact]
    public void Apply_CodelessBuildWarning_IsCountedButNeverNamed()
    {
        // An Exec task's "EXEC : warning : …" carries no code: it counts toward the total, and the list leaves
        // it out rather than printing "(no code)".
        var codeless = $"EXEC : warning : could not lock config file {WarnProjectSuffix}";
        var fixture = WithLinesFirst(LoadFixture("dotnet_test_pass_with_warnings.txt"), codeless);

        var result = _sut.Apply(fixture, exitCode: 0);

        LastLine(result).Should().EndWith(" · 4 build warnings (CS0219×2, CS8602)");
        result.Should().NotContain("no code");

        var onlyCodeless = _sut.Apply(WithLinesFirst(LoadFixture("dotnet_test_all_pass.txt"), codeless), exitCode: 0);

        LastLine(onlyCodeless).Should().EndWith(" · 1 build warning");
    }

    [Fact]
    public void Apply_BuildWarningsRepeatedPerTargetFramework_AreCountedOnce()
    {
        // A multi-targeted project re-reports each warning, closed by "[proj::TargetFramework=…]".
        var fixture = LoadFixture("dotnet_test_pass_with_warnings.txt");
        var repeats = fixture.Split('\n')
            .Where(l => l.Contains(": warning ", StringComparison.Ordinal))
            .Select(l => l.Replace("Warn.Tests.csproj]", "Warn.Tests.csproj::TargetFramework=net10.0]",
                StringComparison.Ordinal))
            .ToArray();
        repeats.Should().HaveCount(3);

        var result = _sut.Apply(WithLinesFirst(fixture, repeats), exitCode: 0);

        LastLine(result).Should().EndWith(BuildWarningsOfTheFixtures);
    }

    private static FilterContext WithChanges(params string[] relativePaths) => new()
    {
        WorkTreeChanges = new Lazy<WorkTreeChanges?>(new WorkTreeChanges(
            relativePaths.Select(path => Path.GetFullPath(path, Path.GetFullPath("/test/project/root")))))
    };

    [Fact]
    public void Apply_WithTheWorkTreeChanges_ListsTheChangedFilesWarningsAboveTheStatusLine()
    {
        // The count covers only the projects this run compiled, so it moves from run to run; which warnings sit in
        // the files the work changed is what an agent wants to know, and those are listed.
        var fixture = LoadFixture("dotnet_test_pass_with_warnings.txt");

        var result = _sut.Apply(fixture, 0, WithChanges("Warn.Tests/WarnTests.cs")).Output;

        result.Should().StartWith("Warn.Tests/WarnTests.cs (3 warnings)\n")
            .And.Contain("  (20,25) CS8602: Dereference of a possibly null reference.\n");
        LastLine(result).Should().EndWith($"{BuildWarningsOfTheFixtures}, 3 in changed files");
    }

    [Fact]
    public void Apply_WithChangesThatRaisedNoWarning_SaysSo()
    {
        var fixture = LoadFixture("dotnet_test_pass_with_warnings.txt");

        var result = _sut.Apply(fixture, 0, WithChanges("Warn.Tests/Other.cs")).Output;

        result.Should().MatchRegex(
            @"^✓ dotnet test: 2 passed \(1 project, [^)]+\) · 3 build warnings \(CS0219×2, CS8602\), none in changed files\n$");
    }

    [Fact]
    public void Apply_FailingRunWithTheWorkTreeChanges_ListsTheWarningsAfterTheFailures()
    {
        // Above the status line, not above the failures: --max-lines keeps the head, and the failures matter more.
        var fixture = LoadFixture("dotnet_test_failures_with_warnings.txt");

        var result = _sut.Apply(fixture, 1, WithChanges("Warn.Tests/WarnTests.cs")).Output;

        result.Should().StartWith("FAILURES (1):\n  Warn.Tests.WarnTests.Measures");
        var lines = result.TrimEnd('\n').Split('\n');
        lines[^5].Should().Be("Warn.Tests/WarnTests.cs (3 warnings)");
        LastLine(result).Should().EndWith($"{BuildWarningsOfTheFixtures}, 3 in changed files");
    }

    [Fact]
    public void Apply_ZeroTestsWithBuildWarnings_NeverAsksForTheWorkTreeChanges()
    {
        // A verdict that carries no build warnings needs no git.
        var fixture = WithLinesFirst(LoadFixture("dotnet_test_zero.txt"), WarnLine("CS0219", 5));
        var context = new FilterContext
        {
            WorkTreeChanges = new Lazy<WorkTreeChanges?>(() => throw new InvalidOperationException("git ran"))
        };

        var act = () => _sut.Apply(fixture, 0, context);

        act.Should().NotThrow();
    }

    [Fact]
    public void Apply_RunWithoutBuildWarnings_NeverAsksForTheWorkTreeChanges()
    {
        var context = new FilterContext
        {
            WorkTreeChanges = new Lazy<WorkTreeChanges?>(() => throw new InvalidOperationException("git ran"))
        };

        var act = () => _sut.Apply(LoadFixture("dotnet_test_all_pass.txt"), 0, context);

        act.Should().NotThrow();
    }

    [Fact]
    public void Apply_RunWithoutBuildWarnings_HasNoSuffix()
    {
        var result = _sut.Apply(LoadFixture("dotnet_test_all_pass.txt"), exitCode: 0);

        result.Should().NotContain("build warnings (");
    }

    [Fact]
    public void Apply_WarningQuotedByAPassingTest_IsNotABuildWarning()
    {
        // A test's own output can look like compiler output (a Roslyn-driven test prints its diagnostics). Only
        // a diagnostic MSBuild closed with its "[project.csproj]" suffix is a build warning.
        const string quoted = "  Program.cs(4,1): warning CS0168: The variable 'y' is declared but never used";
        var fixture = WithLinesFirst(LoadFixture("dotnet_test_all_pass.txt"), quoted);

        var result = _sut.Apply(fixture, exitCode: 0);

        result.Should().NotContain("build warnings (");
        LastLine(result).Should().MatchRegex(@"^✓ dotnet test: 17 passed \(1 project, [^)]+\) · 0 build warnings$");
    }

    [Fact]
    public void Apply_WarningNamedByAFailureMessage_IsNotABuildWarning()
    {
        // The real fixture's failure message quotes "Program.cs(4,1): warning CS0168" without a project suffix.
        var fixture = LoadFixture("dotnet_test_failure_mentions_diagnostic.txt");
        fixture.Should().Contain("warning CS0168");

        var result = _sut.Apply(fixture, exitCode: 1);

        result.Should().NotContain("build warning");
    }

    [Fact]
    public void Apply_ListTestsRunWithBuildWarnings_KeepsItsStatusLineAsIs()
    {
        // A listing is a lookup of names, not a verdict on the build: its status line stays as it is.
        var fixture = WithLinesFirst(LoadFixture("dotnet_test_list_tests_single.txt"), WarnLine("CS0219", 5));

        var result = _sut.Apply(fixture, exitCode: 0);

        result.Should().Be("Beta.Tests.BetaTests.Concatenates\n✓ dotnet test --list-tests: 1 test (1 project)\n");
    }

    [Fact]
    public void Apply_ZeroTestsRunWithBuildWarnings_KeepsItsWarningAsIs()
    {
        var fixture = WithLinesFirst(LoadFixture("dotnet_test_zero.txt"), WarnLine("CS0219", 5));

        var result = _sut.Apply(fixture, exitCode: 0);

        result.Should().Be(_sut.Apply(LoadFixture("dotnet_test_zero.txt"), exitCode: 0));
        result.Should().NotContain("build warning");
    }

    [Fact]
    public void Apply_NestedException_KeepsInnermostCause()
    {
        // xUnit's VSTest adapter prints "Outer : message" and, on the next line, "---- Inner : message". The
        // outer message of the real fixture is over 300 characters, so cutting the joined text at the
        // budget of a run with many failures used to drop the inner exception, which is usually the real cause.
        var block = LoadFixture("dotnet_test_nested_exception.txt").Split('\n')
            .SkipWhile(l => !l.Contains("Failed XN.NestedTests", StringComparison.Ordinal))
            .TakeWhile(l => !l.Contains("Failed!", StringComparison.Ordinal));

        var result = _sut.Apply(ManyFailures(string.Join('\n', block), 15), exitCode: 1);

        result.Should().Contain("---- System.ArgumentException : THE-INNER-CAUSE");
        result.Should().Contain("System.InvalidOperationException : An error occurred while saving");
        MessageLine(result).Length.Should().BeLessThanOrEqualTo(303);
    }

    [Fact]
    public void Apply_NestedExceptionWithALongInnerMessage_CapsTheInnerAtTwoThirdsOfTheMessage()
    {
        var inner = string.Concat(Enumerable.Repeat("0123456789", 40));
        var block = $"""
                       Failed MyTests.Nested [1 ms]
                       Error Message:
                        System.InvalidOperationException : {new string('o', 500)}
                     ---- System.ArgumentException : {inner}
                       Stack Trace:
                          at MyTests.Nested() in /path/Test.cs:line 1
                     """;

        var message = MessageLine(_sut.Apply(ManyFailures(block, 15), exitCode: 1));

        const string marker = "---- System.ArgumentException : ";
        message.Should().EndWith($"{marker}{inner[..(200 - marker.Length)]}...");
        message.Should().StartWith("System.InvalidOperationException : oooo");
        message.Should().Contain("... ---- ");
        message.Length.Should().BeLessThanOrEqualTo(303);
    }

    [Fact]
    public void Apply_ASingleFailure_KeepsAnAggregatedMessageWhole()
    {
        // A FluentAssertions scope or a DI validation error aggregates several failures into one message: with one
        // test failing, all of them fit, where a 300-character cut left the agent grepping the log for the rest.
        var errors = Enumerable.Range(1, 6)
            .Select(i => $"Error while validating the service descriptor 'ServiceType: App.IService{i} Lifetime: "
                         + $"Scoped ImplementationType: App.Service{i}': Unable to resolve service for type "
                         + $"'App.IMissing{i}' while attempting to activate 'App.Service{i}'.")
            .ToList();
        var input = $"""
                       Failed MyTests.Container [1 ms]
                       Error Message:
                        System.AggregateException : Some services are not able to be constructed
                     {string.Join("\n", errors)}
                       Stack Trace:
                          at MyTests.Container() in /path/Test.cs:line 1

                     Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                     """;

        var message = MessageLine(_sut.Apply(input, exitCode: 1));

        message.Should().StartWith("System.AggregateException : Some services are not able to be constructed");
        foreach (var error in errors)
        {
            message.Should().Contain(error);
        }
    }

    [Theory]
    [InlineData(1, 3000)]
    [InlineData(2, 2250)]
    [InlineData(6, 750)]
    [InlineData(15, 300)]
    [InlineData(20, 300)]
    public void Apply_FailureMessages_ShareOneBudget(int failures, int cap)
    {
        // The fewer tests failed, the more of each message is kept: never past 3000 characters for one, never under
        // 300 for any, and the 15 shown (at most) never more than 4500 together.
        var block = $"""
                       Failed MyTests.Long [1 ms]
                       Error Message:
                        {new string('m', 5000)}
                       Stack Trace:
                          at MyTests.Long() in /path/Test.cs:line 1
                     """;

        var message = MessageLine(_sut.Apply(ManyFailures(block, failures), exitCode: 1));

        message.Should().Be($"{new string('m', cap)}...");
    }

    [Fact]
    public void Apply_ThreeLevelsOfNesting_KeepsTheDeepestSegment()
    {
        // xUnit adds four dashes per level ("----", "--------"), as printed for a real three-level chain.
        var block = $"""
                       Failed MyTests.Deep [1 ms]
                       Error Message:
                        System.InvalidOperationException : {new string('o', 400)}
                     ---- System.ArgumentException : middle
                     -------- System.TimeoutException : THE-DEEPEST-CAUSE
                       Stack Trace:
                          at MyTests.Deep() in /path/Test.cs:line 1
                     """;

        var message = MessageLine(_sut.Apply(ManyFailures(block, 15), exitCode: 1));

        message.Should().EndWith("... -------- System.TimeoutException : THE-DEEPEST-CAUSE");
        message.Should().NotContain("middle");
    }

    [Fact]
    public void Apply_NestedExceptionThatFits_IsKeptWhole()
    {
        const string input = """
                               Failed MyTests.Nested [1 ms]
                               Error Message:
                                System.InvalidOperationException : outer
                             ---- System.ArgumentException : inner
                               Stack Trace:
                                  at MyTests.Nested() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        MessageLine(result).Should().Be("System.InvalidOperationException : outer ---- System.ArgumentException : inner");
    }

    [Fact]
    public void Apply_CollectionDiff_KeepsHeaderAndPosition()
    {
        // The real xUnit 2.9.3 failure: header, a "↓ (pos 0)" pointer above Expected/Actual (padded to
        // line up) and a "↑ (pos 0)" pointer below them.
        var fixture = LoadFixture("dotnet_test_assert_diffs.txt");

        var result = _sut.Apply(fixture, exitCode: 1);

        result.Should().Contain(
            "    Assert.Equal() Failure: Collections differ at pos 0 — Expected: [1, 2, 3], Actual: [9, 2, 3]\n");
    }

    [Fact]
    public void Apply_StringDiff_KeepsPosition()
    {
        var fixture = LoadFixture("dotnet_test_assert_diffs.txt");

        var result = _sut.Apply(fixture, exitCode: 1);

        result.Should().Contain(
            "    Assert.Equal() Failure: Strings differ at pos 9 — Expected: \"hello world\", Actual: \"hello wordl\"\n");
    }

    [Fact]
    public void Apply_ValuesDiffWithoutAPointer_KeepsTheHeader()
    {
        const string input = """
                               Failed MyTests.Values [1 ms]
                               Error Message:
                                Assert.Equal() Failure: Values differ
                             Expected: 42
                             Actual:   38
                               Stack Trace:
                                  at MyTests.Values() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        MessageLine(result).Should().Be("Assert.Equal() Failure: Values differ — Expected: 42, Actual: 38");
    }

    [Fact]
    public void Apply_ExpectedAndActualWithSpacesInsideTheValues_OnlyCollapsesThePadding()
    {
        const string input = """
                               Failed MyTests.Padded [1 ms]
                               Error Message:
                                Expected: "a  b"
                             Actual:   "a   c"
                               Stack Trace:
                                  at MyTests.Padded() in /path/Test.cs:line 1

                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 1 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        MessageLine(result).Should().Be("Expected: \"a  b\", Actual: \"a   c\"");
    }

    [Fact]
    public void Apply_MtpMessageOnOneLine_IsKeptAsPrinted()
    {
        // MSTest under Microsoft.Testing.Platform puts "Expected:<…>. Actual:<…>." inside one line that
        // starts with "Assert." – no line starts with "Expected:", so it is joined, not rebuilt.
        var fixture = LoadFixture("dotnet_test_mtp_failures.txt");

        var result = _sut.Apply(fixture, exitCode: 2);

        MessageLine(result).Should().Be(
            "Assert.AreEqual failed. Expected:<-1>. Actual:<1>. 'expected' expression: 'expected', 'actual' expression: 'actual'.");
    }

    [Fact]
    public void Apply_ReqnrollPendingStep_ShowsStepText()
    {
        // Real xUnit + Reqnroll 2.4.1 output: the failure message is only "Test pending: No matching step
        // definition found for one or more steps." followed by the generated binding snippet, and the steps
        // themselves are printed in "Standard Output Messages:", each followed by "-> No matching step
        // definition found for the step.". The snippet used to be all the report showed, cut off.
        var fixture = LoadFixture("dotnet_test_reqnroll_pending.txt");

        var result = _sut.Apply(fixture, exitCode: 1);

        result.Should().Contain("\n    No matching step definition: When the two numbers are exponentiated\n");
        result.Should().NotContain("[Binding]");
        result.Should().NotContain("using System");
    }

    [Fact]
    public void Apply_ReqnrollSeveralPendingSteps_JoinsThemInScenarioOrder()
    {
        var fixture = LoadFixture("dotnet_test_reqnroll_pending.txt");

        var result = _sut.Apply(fixture, exitCode: 1);

        result.Should().Contain(
            "\n    No matching step definition: When the numbers are frobnicated; And the frobnication is verified\n");
    }

    [Fact]
    public void Apply_ReqnrollPendingStep_LeavesTheOtherFailuresAlone()
    {
        var fixture = LoadFixture("dotnet_test_reqnroll_pending.txt");

        var result = _sut.Apply(fixture, exitCode: 1);

        result.Should().Contain("Assert.Equal() Failure: Strings differ at pos 0 — Expected: \"xyz\", Actual: \"cba\"\n");
        result.Should().Contain("System.DivideByZeroException : Attempted to divide by zero.\n");
        result.Should().Contain("✗ dotnet test: 4 failed, 5 passed");
    }

    [Fact]
    public void Apply_ReqnrollPendingStepWithArguments_ShowsTheStepLineNotTheArgument()
    {
        // Reqnroll prints a table or doc string argument under its step, indented by three spaces and
        // introduced by a "--- … step argument ---" line, ahead of the "->" result line.
        const string input = """
                               Failed Pending.Table [3 ms]
                               Error Message:
                                Reqnroll.xUnit.ReqnrollPlugin.XUnitPendingStepException : Test pending: No matching step definition found for one or more steps.
                             using System;
                             using Reqnroll;

                             namespace MyNamespace
                             {
                                 [Binding]
                                 public class StepDefinitions
                                 {
                                 }
                             }

                               Stack Trace:
                                  at Reqnroll.xUnit.ReqnrollPlugin.XUnitRuntimeProvider.TestPending(String message)
                               Standard Output Messages:
                              Given the first number is 50
                              -> done: CalculatorSteps.GivenTheFirstNumberIs(50) (0.0s)
                              When the following users exist
                                --- table step argument ---
                                | name | age |
                                | bob  | 4   |
                              -> No matching step definition found for the step. Use the following code to create one:
                                      [When("the following users exist")]
                                      public void WhenTheFollowingUsersExist(DataTable dataTable)
                                      {
                                          _scenarioContext.Pending();
                                      }

                              Then the payload is
                                --- multiline step argument ---
                                {"a": 1}
                              -> No matching step definition found for the step. Use the following code to create one:
                                      [Then("the payload is")]
                                      public void ThenThePayloadIs(string multilineText)
                                      {
                                          _scenarioContext.Pending();
                                      }



                             Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 3 ms - Tests.dll
                             """;

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Contain(
            "\n    No matching step definition: When the following users exist; Then the payload is\n");
    }

    private static FilterContext ShowOutput { get; } = new()
    {
        Test = new TestOptions(Names: false, ShowOutput: true, FailOnEmpty: false)
    };

    [Fact]
    public void Apply_ShowOutput_VsTest_ListsOutputUnderFailure()
    {
        var fixture = LoadFixture("dotnet_test_output_vstest_fail.txt");

        var result = _sut.Apply(fixture, exitCode: 1, ShowOutput).Output;

        result.Should().Contain(
            "    at UnitTest1.cs:line 14\n" +
            "    output:\n" +
            "      first line of output\n" +
            "      second line of output\n" +
            "      third line of output\n" +
            "✗ dotnet test: 1 failed, 1 passed");
        result.TrimEnd('\n').Split('\n')[^1].Should().StartWith("✗ dotnet test: 1 failed");
        _sut.Apply(fixture, exitCode: 1).Should().NotContain("output:").And.NotContain("first line");
    }

    [Fact]
    public void Apply_ShowOutput_Mtp_ListsOutputUnderFailure()
    {
        var fixture = LoadFixture("dotnet_test_mtp_output_fail.txt");

        var result = _sut.Apply(fixture, exitCode: 2, ShowOutput).Output;

        result.Should().Contain(
            "    output:\n" +
            "      console line one\n" +
            "      console line two\n" +
            "      TestContext Messages:\n" +
            "      context line three\n" +
            "✗ dotnet test: 1 failed, 1 passed");
        _sut.Apply(fixture, exitCode: 2).Should().NotContain("console line").And.NotContain("output:");
    }

    [Fact]
    public void Apply_ShowOutput_CapsAt20Lines()
    {
        var many = string.Join('\n', Enumerable.Range(1, 25).Select(n => $" output line {n}"));
        var fixture = LoadFixture("dotnet_test_output_vstest_fail.txt")
            .Replace(" first line of output\n second line of output\n third line of output", many,
                StringComparison.Ordinal);

        var result = _sut.Apply(fixture, exitCode: 1, ShowOutput).Output;

        result.Should().Contain("      output line 20\n      … 5 more lines (dtk log)\n")
            .And.NotContain("output line 21");
    }

    [Fact]
    public void Apply_ShowOutput_CapSingular()
    {
        var many = string.Join('\n', Enumerable.Range(1, 21).Select(n => $" output line {n}"));
        var fixture = LoadFixture("dotnet_test_output_vstest_fail.txt")
            .Replace(" first line of output\n second line of output\n third line of output", many,
                StringComparison.Ordinal);

        _sut.Apply(fixture, exitCode: 1, ShowOutput).Output.Should().Contain("… 1 more line (dtk log)\n");
    }

    [Fact]
    public void Apply_NoStackTrace_DoesNotFoldOutputIntoMessage()
    {
        // A failure whose report has no stack trace: the test's output must not become part of its message.
        var fixture = LoadFixture("dotnet_test_output_vstest_fail.txt");
        var start = fixture.IndexOf("  Stack Trace:", StringComparison.Ordinal);
        var end = fixture.IndexOf("  Standard Output Messages:", StringComparison.Ordinal);
        var noTrace = fixture.Remove(start, end - start)
            .Replace("Assert.Equal() Failure: Values differ\nExpected: 4\nActual:   5", "Boom: plain message",
                StringComparison.Ordinal);

        var plain = _sut.Apply(noTrace, exitCode: 1);
        var shown = _sut.Apply(noTrace, exitCode: 1, ShowOutput).Output;

        MessageLine(plain).Should().Be("Boom: plain message");
        plain.Should().NotContain("output:");
        shown.Should().Contain("    output:\n      first line of output\n      second line of output\n");
        MessageLine(shown).Should().Be(MessageLine(plain));
    }

    [Theory]
    [InlineData("dotnet_test_output_vstest_fail.txt", 1)]
    [InlineData("dotnet_test_mtp_output_fail.txt", 2)]
    public void Apply_ShowOutput_Crlf(string name, int exitCode)
    {
        var fixture = LoadFixture(name);

        var result = _sut.Apply(fixture.ReplaceLineEndings("\r\n"), exitCode, ShowOutput).Output;

        result.Should().NotContain("\r").And.Be(_sut.Apply(fixture, exitCode, ShowOutput).Output);
    }

    private static FilterContext Names { get; } = new()
    {
        Test = new TestOptions(Names: true, ShowOutput: false, FailOnEmpty: false)
    };

    [Fact]
    public void Apply_Names_GroupsByClass()
    {
        // VSTest's normal console logger, xUnit v2: SampleApp.Tests with a [Theory] class beside it.
        var fixture = LoadFixture("dotnet_test_names_vstest.txt");

        var result = _sut.Apply(fixture, exitCode: 1, Names).Output;

        result.Should().Be(
            "FAILURES (1):\n" +
            "  SampleApp.Tests.IntentionallyFailingTests.AlwaysFails [2 ms]\n" +
            "    Intentional failure\n" +
            "    at SampleApp.Tests/IntentionallyFailingTests.cs:line 8\n" +
            "✓ SampleApp.Tests.ParserTests (1):\n" +
            "  Parses ×4\n" +
            "✓ SampleApp.Tests.SampleTests (3):\n" +
            "  String_IsNotEmpty\n" +
            "  List_ContainsExpectedItems\n" +
            "  Addition_ReturnsCorrectResult\n" +
            "✗ dotnet test: 1 failed, 7 passed (1 project, 0.50s)\n");
    }

    [Fact]
    public void Apply_Names_TheoryWithDotsAndParens()
    {
        // Review Focus 4: the class is split at the last '.' before the first '(', so the rows
        // Parses(value: 1.5), Parses(value: "a.b/c") and Parses(value: "x(y)") are one method of one class.
        var fixture = LoadFixture("dotnet_test_names_vstest.txt");

        var result = _sut.Apply(fixture, exitCode: 1, Names).Output;

        result.Should().Contain("✓ SampleApp.Tests.ParserTests (1):\n  Parses ×4\n")
            .And.NotContain("a.b/c").And.NotContain("1.5");
    }

    [Fact]
    public void Apply_Names_MtpMsTest_GroupsUnderAssembly()
    {
        // MSTest under MTP prints a bare display name ("Parses (1.5)") and, below it, the assembly it came from.
        var pass = LoadFixture("dotnet_test_mtp_detailed_pass.txt");
        var fail = LoadFixture("dotnet_test_mtp_detailed_fail.txt");

        _sut.Apply(pass, exitCode: 0, Names).Output.Should().Be(
            "✓ Alpha.Tests.dll (5):\n  Adds\n  Subtracts\n  Parses ×3\n  Divides\n  Joins\n" +
            "✓ dotnet test: 7 passed (1 project, 0.31s)\n");
        _sut.Apply(fail, exitCode: 2, Names).Output.Should().EndWith(
            "    at Alpha.Tests/CalculatorTests.cs:line 22\n" +
            "✓ Alpha.Tests.dll (4):\n  Adds\n  Subtracts\n  Parses ×3\n  Joins\n" +
            "✗ dotnet test: 1 failed, 6 passed (1 project, 0.32s)\n");
    }

    [Fact]
    public void Apply_Names_XunitV3()
    {
        var fixture = LoadFixture("dotnet_test_mtp_xunit3_detailed.txt");

        var result = _sut.Apply(fixture, exitCode: 2, Names).Output;

        result.Should().EndWith(
            "    at Beta.Tests/Tests.cs:line 15\n" +
            "✓ Beta.Tests.ParserTests (1):\n  Parses ×4\n" +
            "✓ Beta.Tests.CalculatorTests (2):\n  Subtracts\n  Adds\n" +
            "✗ dotnet test: 1 failed, 6 passed (1 project, 0.47s)\n");
    }

    [Fact]
    public void Apply_Names_NotInOutput_Warns()
    {
        // The minimal logger prints no name: say so rather than list nothing.
        var fixture = LoadFixture("dotnet_test_all_pass.txt");

        var result = _sut.Apply(fixture, exitCode: 0, Names).Output;

        result.Should().Be("⚠ --names: passed test names not in the output\n" + _sut.Apply(fixture, exitCode: 0));
        LastLine(result).Should().StartWith("✓ dotnet test: 17 passed");
    }

    [Theory]
    [InlineData("dotnet_test_names_vstest.txt", 1)]
    [InlineData("dotnet_test_mtp_detailed_pass.txt", 0)]
    [InlineData("dotnet_test_mtp_detailed_fail.txt", 2)]
    [InlineData("dotnet_test_mtp_xunit3_detailed.txt", 2)]
    public void Apply_NoNamesFlag_ListsNoName(string name, int exitCode)
    {
        var fixture = LoadFixture(name);

        _sut.Apply(fixture, exitCode).Should().NotContain("Parses").And.NotContain("--names");
    }

    [Theory]
    [InlineData("dotnet_test_zero.txt", 0)]
    [InlineData("dotnet_test_mtp_zero.txt", 8)]
    [InlineData("dotnet_test_skipped_only.txt", 0)]
    [InlineData("dotnet_test_missing_project.txt", 1)]
    public void Apply_Names_NoPassedTest_AddsNothing(string name, int exitCode)
    {
        // No test passed, so there is no name to miss; and a run left to the raw tail must stay empty.
        var fixture = LoadFixture(name);

        _sut.Apply(fixture, exitCode, Names).Output.Should().Be(_sut.Apply(fixture, exitCode));
    }

    [Fact]
    public void Apply_Names_MtpTwoAssemblies_GroupsEachUnderItsOwn()
    {
        // Parallel test apps announce themselves first and interleave their results: the "from" line under each
        // result, not the last "Running tests from", says which assembly a bare name belongs to.
        var fixture = LoadFixture("dotnet_test_mtp_detailed_pass.txt");
        const string alpha = "/test/project/root/Alpha.Tests/bin/Debug/net10.0/Alpha.Tests.dll (net10.0|x64)";
        const string beta = "/test/project/root/Beta.Tests/bin/Debug/net10.0/Beta.Tests.dll (net10.0|x64)";
        var twoApps = fixture
            .Replace($"Running tests from {alpha}\n", $"Running tests from {alpha}\nRunning tests from {beta}\n",
                StringComparison.Ordinal)
            .Replace($"passed Joins (0ms)\n  from {alpha}", $"passed Joins (0ms)\n  from {beta}",
                StringComparison.Ordinal);

        var result = _sut.Apply(twoApps, exitCode: 0, Names).Output;

        result.Should().StartWith(
            "✓ Alpha.Tests.dll (4):\n  Adds\n  Subtracts\n  Parses ×3\n  Divides\n" +
            "✓ Beta.Tests.dll (1):\n  Joins\n");
    }

    [Fact]
    public void Apply_Names_MtpWithoutFromLines_UsesTheOnlyAssembly()
    {
        var fixture = LoadFixture("dotnet_test_mtp_detailed_pass.txt");
        var noFrom = string.Join('\n', fixture.Split('\n').Where(l => !l.StartsWith("  from ", StringComparison.Ordinal)));

        var single = _sut.Apply(noFrom, exitCode: 0, Names).Output;
        var two = _sut.Apply(noFrom.Replace("Running tests from", "Running tests from /x/Other.dll (net10.0|x64)\nRunning tests from",
            StringComparison.Ordinal), exitCode: 0, Names).Output;

        single.Should().StartWith("✓ Alpha.Tests.dll (5):\n  Adds\n  Subtracts\n  Parses ×3\n  Divides\n  Joins\n");
        two.Should().StartWith("✓ (unknown class) (5):\n  Adds\n  Subtracts\n  Parses ×3\n  Divides\n  Joins\n");
    }

    [Fact]
    public void Apply_Names_MsTestUnderVsTest_GroupsUnderAssembly()
    {
        // VSTest's normal console logger, MSTest: bare method names, tied to their assembly by the
        // "Test run for <path>/SampleApp.Tests.MSTest.dll" header above them.
        var fixture = LoadFixture("dotnet_test_names_mstest_vstest.txt");

        var result = _sut.Apply(fixture, exitCode: 1, Names).Output;

        result.Should().EndWith(
            "✓ SampleApp.Tests.MSTest.dll (3):\n  Addition_Returns_Correct_Result\n  String_StartsWith_Expected_Prefix\n  Add_Returns_Sum ×3\n" +
            "✗ dotnet test: 3 failed, 5 passed (1 project, 0.42s)\n").And.NotContain("(unknown class)");
    }

    [Fact]
    public void Apply_Names_MsTestUnderVsTest_SeveralRunsInFlight_StayUnknown()
    {
        // Real lines: a second assembly's header (from the multi-project fixture) before the results, as parallel
        // projects print them. Either assembly may own a bare name, so none is attributed.
        var fixture = LoadFixture("dotnet_test_names_mstest_vstest.txt");
        const string beta = "Test run for /test/project/root/Beta.Tests/bin/Debug/net10.0/Beta.Tests.dll " +
                            "(.NETCoreApp,Version=v10.0)\n";
        var twoRuns = fixture.Replace("A total of 1 test files matched", beta + "A total of 1 test files matched",
            StringComparison.Ordinal);

        var result = _sut.Apply(twoRuns, exitCode: 1, Names).Output;

        result.Should().Contain(
            "✓ (unknown class) (3):\n  Addition_Returns_Correct_Result\n  String_StartsWith_Expected_Prefix\n  Add_Returns_Sum ×3\n");
    }

    [Fact]
    public void Apply_Names_MsTestUnderVsTest_NoHeader_UsesTheClosingSummary()
    {
        // Real lines: the results without their header (a log cut at the top), closed by the minimal logger's
        // summary line of a real run of the same project, which names the assembly.
        var fixture = LoadFixture("dotnet_test_names_mstest_vstest.txt");
        const string summary = "Failed!  - Failed:     3, Passed:     5, Skipped:     0, Total:     8, Duration: 31 ms" +
                               " - SampleApp.Tests.MSTest.dll (net10.0)";
        var lines = fixture.Split('\n');
        var results = lines.SkipWhile(l => !l.StartsWith("  Failed ", StringComparison.Ordinal))
            .TakeWhile(l => !l.StartsWith("Test Run Failed.", StringComparison.Ordinal));
        var cut = string.Join('\n', results) + summary + "\n";

        var result = _sut.Apply(cut, exitCode: 1, Names).Output;

        result.Should().Contain(
            "✓ SampleApp.Tests.MSTest.dll (3):\n  Addition_Returns_Correct_Result\n  String_StartsWith_Expected_Prefix\n  Add_Returns_Sum ×3\n");
    }

    [Theory]
    [InlineData("dotnet_test_names_vstest.txt", 1)]
    [InlineData("dotnet_test_names_mstest_vstest.txt", 1)]
    [InlineData("dotnet_test_mtp_detailed_pass.txt", 0)]
    [InlineData("dotnet_test_mtp_detailed_fail.txt", 2)]
    [InlineData("dotnet_test_mtp_xunit3_detailed.txt", 2)]
    public void Apply_Names_Crlf(string name, int exitCode)
    {
        var fixture = LoadFixture(name);

        var result = _sut.Apply(fixture.ReplaceLineEndings("\r\n"), exitCode, Names).Output;

        result.Should().NotContain("\r").And.Be(_sut.Apply(fixture, exitCode, Names).Output);
    }

    private const string LocalizedRemedy = "run it through dtk dotnet test, or set DOTNET_CLI_UI_LANGUAGE=en";

    /// <summary>The non-blank lines of <paramref name="text"/>, without carriage returns.</summary>
    /// <param name="text">The text to split.</param>
    private static string[] NonBlankLines(string text) =>
        [.. text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0)];

    [Fact]
    public void Apply_Localized_TailThenRemedy()
    {
        var fixture = LoadFixture("dotnet_test_localized_fr_fail.txt");

        var result = _sut.Apply(fixture, exitCode: 1);

        var lines = NonBlankLines(result);
        lines[^1].Should().Be($"✗ dotnet test failed (exit 1): output is localized (fr) — {LocalizedRemedy}");
        lines[..^1].Should().Equal(NonBlankLines(fixture), "the raw output fits the 40-line tail whole");
        result.Should().EndWith("\n");
    }

    [Fact]
    public void Apply_Localized_Pass_Warns()
    {
        var fixture = LoadFixture("dotnet_test_localized_fr_pass.txt");

        var result = _sut.Apply(fixture, exitCode: 0);

        var lines = NonBlankLines(result);
        lines[^1].Should().Be($"⚠ dotnet test: output is localized (fr) — {LocalizedRemedy}");
        lines[..^1].Should().Equal(NonBlankLines(fixture));
    }

    [Theory]
    [InlineData("dotnet_test_localized_de_fail.txt", 1, "✗ dotnet test failed (exit 1): output is localized (de)")]
    [InlineData("dotnet_test_localized_ja_fail.txt", 1, "✗ dotnet test failed (exit 1): output is localized (ja)")]
    [InlineData("dotnet_test_mtp_localized_fr_fail.txt", 2,
        "✗ dotnet test failed (exit 2): output is localized (fr)")]
    [InlineData("dotnet_test_mtp_localized_de_pass.txt", 0, "⚠ dotnet test: output is localized (de)")]
    [InlineData("dotnet_test_mtp_localized_ja_fail.txt", 2,
        "✗ dotnet test failed (exit 2): output is localized (ja)")]
    public void Apply_Localized_StatusNamesCultureAndRemedy(string name, int exitCode, string status)
    {
        var result = _sut.Apply(LoadFixture(name), exitCode);

        NonBlankLines(result)[^1].Should().Be($"{status} — {LocalizedRemedy}");
    }

    [Theory]
    // A passing run dtk cannot read: --fail-on-empty cannot confirm a test ran, so it fails closed.
    [InlineData("dotnet_test_localized_fr_pass.txt", "fr")]
    [InlineData("dotnet_test_mtp_localized_de_pass.txt", "de")]
    public void Apply_Localized_FailOnEmpty_FailsClosed(string name, string culture)
    {
        var fixture = LoadFixture(name);

        var result = _sut.Apply(fixture, exitCode: 0, FailOnEmpty);

        result.NoTestsMatched.Should().BeTrue("the pipeline's --fail-on-empty rule turns it into exit 8");
        var lines = NonBlankLines(result.Output);
        lines[^1].Should().Be(
            $"✗ dotnet test: output is localized ({culture}) — --fail-on-empty could not confirm a test ran; " +
            LocalizedRemedy);
        lines[..^1].Should().Equal(NonBlankLines(fixture));
    }

    [Theory]
    // A failed run keeps its own code, and a run without the flag keeps today's report.
    [InlineData("dotnet_test_localized_fr_fail.txt", 1, true)]
    [InlineData("dotnet_test_localized_fr_pass.txt", 0, false)]
    public void Apply_Localized_OnlyAZeroExitWithFailOnEmpty_ReportsNoTestsMatched(
        string name, int exitCode, bool failOnEmpty)
    {
        var fixture = LoadFixture(name);
        var context = failOnEmpty ? FailOnEmpty : FilterContext.Unknown;

        var result = _sut.Apply(fixture, exitCode, context);

        result.NoTestsMatched.Should().BeFalse();
        result.Output.Should().Be(_sut.Apply(fixture, exitCode));
    }

    [Fact]
    public void Apply_Localized_KeepsOnlyTheLast40Lines()
    {
        var noise = string.Concat(Enumerable.Range(1, 50).Select(i => $"ligne {i}\n"));
        var fixture = noise + LoadFixture("dotnet_test_localized_fr_fail.txt");

        var lines = NonBlankLines(_sut.Apply(fixture, exitCode: 1));

        lines.Should().HaveCount(41);
        lines[..^1].Should().Equal(NonBlankLines(fixture)[^40..]);
    }

    [Theory]
    [InlineData("dotnet_test_localized_fr_fail.txt", 1)]
    [InlineData("dotnet_test_localized_fr_pass.txt", 0)]
    [InlineData("dotnet_test_mtp_localized_ja_fail.txt", 2)]
    public void Apply_Localized_Crlf(string name, int exitCode)
    {
        var fixture = LoadFixture(name);

        var result = _sut.Apply(fixture.ReplaceLineEndings("\r\n"), exitCode);

        result.Should().Contain("output is localized").And.NotContain("\r").And.Be(_sut.Apply(fixture, exitCode));
    }

    [Fact]
    public void Apply_UnrecognizedEnglish_StaysEmptyForThePipelineFallback()
    {
        _sut.Apply("some unrelated output\n", exitCode: 1).Should().BeEmpty();
    }

    [Fact]
    public void Apply_IdenticalFailures_AreGroupedWithTheirCountAndEveryName()
    {
        var input = string.Concat(Enumerable.Range(1, 5).Select(i => VsTestFailure($"MyTests.T{i}", "boom")))
                    + SummaryLine(5);

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().Be("FAILURES (5):\n  5 failed the same way: MyTests.T1, MyTests.T2, MyTests.T3, MyTests.T4, MyTests.T5\n"
                           + "    boom\n    at ../../../path/Test.cs:line 1\n"
                           + "✗ dotnet test: 5 failed, 0 passed (1 project, 0.01s)\n");
    }

    [Fact]
    public void Apply_GroupAboveTheFailureLimit_NamesTheFirstThreeAndCountsTheRest()
    {
        var input = string.Concat(Enumerable.Range(1, 16).Select(i => VsTestFailure($"MyTests.T{i}", "boom")))
                    + SummaryLine(16);

        _sut.Apply(input, exitCode: 1).Should()
            .Contain("  16 failed the same way: MyTests.T1, MyTests.T2, MyTests.T3 +13 more\n");
    }

    [Fact]
    public void Apply_FailuresWithTheSameMessageAndNoLocation_AreNotGrouped()
    {
        var input = string.Concat(Enumerable.Range(1, 3).Select(i =>
            $"  Failed MyTests.T{i} [1 ms]\n  Error Message:\n   Assert.True() Failure\n\n"))
            + SummaryLine(3);

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().NotContain("failed the same way").And.Contain("  MyTests.T1 [1 ms]")
            .And.Contain("  MyTests.T2 [1 ms]").And.Contain("  MyTests.T3 [1 ms]");
    }

    [Fact]
    public void Apply_LargestGroupComesFirst_ThenSinglesInOrder()
    {
        var input = VsTestFailure("MyTests.S1", "a") + VsTestFailure("MyTests.H1", "d")
                    + VsTestFailure("MyTests.H2", "d") + VsTestFailure("MyTests.G1", "b")
                    + VsTestFailure("MyTests.G2", "b") + VsTestFailure("MyTests.G3", "b")
                    + VsTestFailure("MyTests.S2", "c") + SummaryLine(7);

        var lines = _sut.Apply(input, exitCode: 1).Split('\n');

        lines.Where(l => l.StartsWith("  MyTests.", StringComparison.Ordinal)
                         || l.Contains("failed the same way", StringComparison.Ordinal)).Should()
            .Equal("  3 failed the same way: MyTests.G1, MyTests.G2, MyTests.G3",
                "  2 failed the same way: MyTests.H1, MyTests.H2", "  MyTests.S1 [1 ms]", "  MyTests.S2 [1 ms]");
    }

    [Fact]
    public void Apply_FailuresShowingNeitherMessageNorLocation_AreNotGrouped()
    {
        const string input = "  Failed MyTests.A [1 ms]\n  Failed MyTests.B [1 ms]\n"
                             + "Failed!  - Failed: 2, Passed: 0, Skipped: 0, Total: 2, Duration: 10 ms - Tests.dll\n";

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().NotContain("failed the same way").And.Contain("  MyTests.A [1 ms]")
            .And.Contain("  MyTests.B [1 ms]");
    }

    [Theory]
    [InlineData("boom", 1, "bang", 1)]
    [InlineData("boom", 1, "boom", 2)]
    public void Apply_FailuresDifferingInMessageOrLocation_StayApart(string messageA, int lineA, string messageB,
        int lineB)
    {
        var input = VsTestFailure("MyTests.A", messageA, lineA) + VsTestFailure("MyTests.B", messageB, lineB)
                    + SummaryLine(2);

        var result = _sut.Apply(input, exitCode: 1);

        result.Should().NotContain("failed the same way").And.Contain("  MyTests.A [1 ms]")
            .And.Contain("  MyTests.B [1 ms]");
    }

    [Fact]
    public void Apply_ManyGroups_PlusMoreCountsTheTestsNotShown()
    {
        var input = string.Concat(Enumerable.Range(1, 16).SelectMany(g => new[]
            {
                VsTestFailure($"MyTests.G{g}A", $"message {g}"), VsTestFailure($"MyTests.G{g}B", $"message {g}")
            }))
            + SummaryLine(32);

        var lines = _sut.Apply(input, exitCode: 1).Split('\n');

        var headings = lines.Where(l => l.Contains("failed the same way", StringComparison.Ordinal)).ToList();
        headings.Should().HaveCount(15);
        headings[0].Should().Be("  2 failed the same way: MyTests.G1A, MyTests.G1B");
        string.Join('\n', lines).Should().NotContain("MyTests.G16A");
        lines.Should().Contain("+2 more failures");
    }

    [Fact]
    public void Apply_ShowOutput_GroupsOnlyIdenticalOutputs()
    {
        var input = VsTestFailure("MyTests.A", "boom", output: "same") + VsTestFailure("MyTests.B", "boom", output: "same")
                    + VsTestFailure("MyTests.C", "boom", output: "other") + SummaryLine(3);

        var shown = _sut.Apply(input, exitCode: 1, ShowOutput).Output;
        var plain = _sut.Apply(input, exitCode: 1);

        shown.Should().Contain("  2 failed the same way: MyTests.A, MyTests.B\n    boom\n")
            .And.Contain("    output:\n      same\n").And.Contain("  MyTests.C [1 ms]");
        plain.Should().Contain("  3 failed the same way: MyTests.A, MyTests.B, MyTests.C");
    }

    [Fact]
    public void Apply_SameTestFailingTwice_IsNamedOnceWithItsCount()
    {
        var input = VsTestFailure("MyTests.T1", "boom") + VsTestFailure("MyTests.T1", "boom") + SummaryLine(2);

        _sut.Apply(input, exitCode: 1).Should().Contain("  2 failed the same way: MyTests.T1 ×2\n");
    }

    [Fact]
    public void Apply_IdenticalFailuresWithCrlf_AreGrouped()
    {
        var input = VsTestFailure("MyTests.T1", "boom") + VsTestFailure("MyTests.T2", "boom") + SummaryLine(2);

        var result = _sut.Apply(input.ReplaceLineEndings("\r\n"), exitCode: 1);

        result.Should().NotContain("\r").And.Be(_sut.Apply(input, exitCode: 1))
            .And.Contain("  2 failed the same way: MyTests.T1, MyTests.T2\n");
    }

    [Fact]
    public Task Apply_IdenticalFailuresFixture_MatchesSnapshot()
    {
        var fixture = LoadFixture("dotnet_test_identical_failures.txt");
        var result = _sut.Apply(fixture, exitCode: 1);
        return Verify(result);
    }

    private static FilterContext Capped(int maxLines) => new() { MaxLines = maxLines };

    private static string ThreeFailures() =>
        VsTestFailure("MyTests.A", "boom a", 1) + VsTestFailure("MyTests.B", "boom b", 2)
        + VsTestFailure("MyTests.C", "boom c", 3) + SummaryLine(3);

    [Fact]
    public void Apply_CapBelowTheFullListing_ListsOneLinePerFailure()
    {
        var result = _sut.Apply(ThreeFailures(), 1, Capped(4));

        result.Output.Should().Be("FAILURES (3), one line each:\n  MyTests.A — boom a (Test.cs:1)\n"
                                  + "  MyTests.B — boom b (Test.cs:2)\n  MyTests.C — boom c (Test.cs:3)\n"
                                  + "✗ dotnet test: 3 failed, 0 passed (1 project, 0.01s)\n");
    }

    [Fact]
    public void Apply_CapTheFullListingFits_IsTheUncappedOutput()
    {
        var input = ThreeFailures();

        _sut.Apply(input, 1, Capped(10)).Output.Should().Be(_sut.Apply(input, exitCode: 1));
        _sut.Apply(input, 1, Capped(9)).Output.Should().StartWith("FAILURES (3), one line each:\n");
    }

    [Fact]
    public void Apply_Compact_GroupedFailuresTakeOneLine()
    {
        var input = string.Concat(Enumerable.Range(1, 5).Select(i => VsTestFailure($"MyTests.T{i}", "boom")))
                    + VsTestFailure("MyTests.Z", "other", 9) + SummaryLine(6);

        var lines = _sut.Apply(input, 1, Capped(2)).Output.Split('\n');

        lines[1].Should().Be("  5 failed the same way: MyTests.T1, MyTests.T2, MyTests.T3, MyTests.T4, MyTests.T5"
                             + " — boom (Test.cs:1)");
        lines[2].Should().Be("  MyTests.Z — other (Test.cs:9)");
    }

    [Fact]
    public void Apply_Compact_FailureWithoutALocation_HasNoParentheses()
    {
        var noLocation = string.Concat(Enumerable.Range(1, 3).Select(i =>
            $"  Failed MyTests.T{i} [1 ms]\n  Error Message:\n   Assert.True() Failure\n\n")) + SummaryLine(3);
        const string neither = "  Failed MyTests.A [1 ms]\n  Failed MyTests.B [1 ms]\n"
                               + "Failed!  - Failed: 2, Passed: 0, Skipped: 0, Total: 2, Duration: 10 ms - Tests.dll\n";

        _sut.Apply(noLocation, 1, Capped(3)).Output.Split('\n')[1].Should()
            .Be("  MyTests.T1 — Assert.True() Failure");
        var lines = _sut.Apply(neither, 1, Capped(1)).Output.Split('\n');
        lines[1].Should().Be("  MyTests.A");
        lines[2].Should().Be("  MyTests.B");
    }

    [Fact]
    public void Apply_Compact_CutsTheMessageAt120Characters()
    {
        var input = VsTestFailure("MyTests.A", new string('x', 200)) + VsTestFailure("MyTests.B", "other", 2)
                    + SummaryLine(2);

        _sut.Apply(input, 1, Capped(1)).Output.Split('\n')[1].Should()
            .Be("  MyTests.A — " + new string('x', 120) + "... (Test.cs:1)");
    }

    [Fact]
    public void Apply_Compact_IgnoresShowOutputAndNames()
    {
        var input = VsTestFailure("MyTests.A", "a", 1, "same") + VsTestFailure("MyTests.B", "b", 2, "same")
                    + VsTestFailure("MyTests.C", "c", 3, "same")
                    + "Failed!  - Failed: 3, Passed: 2, Skipped: 0, Total: 5, Duration: 10 ms - Tests.dll\n";
        var options = new TestOptions(Names: true, ShowOutput: true);

        var capped = _sut.Apply(input, 1, new FilterContext { MaxLines = 2, Test = options }).Output;
        var uncapped = _sut.Apply(input, 1, new FilterContext { MaxLines = 0, Test = options }).Output;

        capped.Should().NotContain("output:").And.NotContain("--names");
        uncapped.Should().Contain("output:").And.Contain("--names");
    }

    [Fact]
    public void Apply_TwelveFailuresFixture_CappedAtSix_NamesEveryFailureOnOneLine()
    {
        var lines = _sut.Apply(LoadFixture("dotnet_test_twelve_failures.txt"), 1, Capped(6)).Output
            .TrimEnd('\n').Split('\n');

        lines.Should().HaveCount(14);
        lines[0].Should().Be("FAILURES (12), one line each:");
        lines.Skip(1).Take(12).Should().AllSatisfy(l => l.Should().MatchRegex(
            @"^  SampleApp\.Tests\.MultiFailure\.\S+.* — .+ \(\w+\.cs:\d+\)$"));
        lines[13].Should().StartWith("✗ dotnet test: 12 failed, 9 passed (1 project, ");
        lines.Should().Contain(l => l.StartsWith("  SampleApp.Tests.MultiFailure.ExceptionTests.Throws_InvalidOperation",
                                       StringComparison.Ordinal)
                                    && l.EndsWith(" — System.InvalidOperationException : Simulated "
                                                  + "invalid-operation during test (ExceptionTests.cs:11)",
                                        StringComparison.Ordinal));
        string.Join('\n', lines).Should().NotContain("\r");
    }

    [Fact]
    public void Apply_Condensed_IsTrueExactlyWhenTheCompactListingIsReturned()
    {
        var input = ThreeFailures();

        var uncapped = _sut.Apply(input, 1, FilterContext.Unknown);
        var fits = _sut.Apply(input, 1, Capped(10));
        var compact = _sut.Apply(input, 1, Capped(4));

        uncapped.Condensed.Should().BeFalse();
        fits.Condensed.Should().BeFalse();
        compact.Condensed.Should().BeTrue();
        compact.Output.Should().StartWith("FAILURES (3), one line each:\n");
    }

    [Fact]
    public void Apply_NamesOverAStrayFailureShapedBlock_UnderACap_IsTheUncappedResult()
    {
        // A passing run whose output holds a failure-shaped line renders no failure listing, so a cap has nothing
        // to condense: the names it lists are cut by the pipeline's cap like any other output.
        const string input = "  Passed MyTests.A [1 ms]\n  Passed MyTests.B [1 ms]\n  Passed MyTests.C [1 ms]\n"
                             + "  Failed to connect [500 ms]\n"
                             + "Passed!  - Failed: 0, Passed: 3, Skipped: 0, Total: 3, Duration: 10 ms - Tests.dll\n";
        var names = new TestOptions(Names: true);

        var uncapped = _sut.Apply(input, 0, new FilterContext { Test = names });
        var capped = _sut.Apply(input, 0, new FilterContext { MaxLines = 3, Test = names });

        uncapped.Output.Should().Contain("  A\n").And.NotContain("FAILURES");
        OutputCap.BodyLineCount(uncapped.Output).Should().BeGreaterThan(3);
        capped.Should().Be(uncapped);
    }

    [Fact]
    public void Apply_Compact_MoreThanFifteenFailures_ListsEveryOne()
    {
        var input = string.Concat(Enumerable.Range(1, 16).Select(i => VsTestFailure($"MyTests.T{i}", $"boom {i}", i)))
                    + SummaryLine(16);

        var lines = _sut.Apply(input, 1, Capped(1)).Output.TrimEnd('\n').Split('\n');

        lines.Should().HaveCount(18);
        lines[0].Should().Be("FAILURES (16), one line each:");
        lines.Skip(1).Take(16).Should().Equal(
            Enumerable.Range(1, 16).Select(i => $"  MyTests.T{i} — boom {i} (Test.cs:{i})"));
        string.Join('\n', lines).Should().NotContain("more failures");
    }

    [Fact]
    public void Apply_ShowOutput_AdapterLineInsideStandardOutput_IsNotCapturedOutput()
    {
        const string adapter = "[xUnit.net 00:00:00.19]     MyTests.T2 [FAIL]\n";
        const string head = "  Failed MyTests.T1 [5 ms]\n  Error Message:\n   boom\n  Stack Trace:\n"
                            + "     at MyTests.T1() in /src/Tests.cs:line 7\n  Standard Output Messages:\n hello\n";
        const string tail = " world\n\n"
                            + "Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 10 ms - Tests.dll\n";

        var output = _sut.Apply(head + adapter + tail, 1, ShowOutput).Output;

        output.Should().Be(_sut.Apply(head + tail, 1, ShowOutput).Output)
            .And.Contain("hello").And.Contain("world").And.NotContain("xUnit.net");
    }

    [Fact]
    public void Apply_AdapterLineAfterErrorMessage_IsNotTheMessage()
    {
        const string adapterOne = "[xUnit.net 00:00:00.19]     MyTests.T2 [FAIL]\n";
        const string adapterTwo = "[xUnit.net 00:00:00.20]     MyTests.T3 [FAIL]\n";
        const string summary = "Failed!  - Failed:     1, Passed:     2, Skipped:     0, Total:     3, Duration: 10 ms"
                               + " - T.dll (net10.0)\n";
        const string input = "  Failed MyTests.T1 [5 ms]\n  Error Message:\n" + adapterOne + "   boom\n  Stack Trace:\n"
                    + adapterTwo + "     at MyTests.T1() in /src/Tests.cs:line 7\n" + summary;
        const string without = "  Failed MyTests.T1 [5 ms]\n  Error Message:\n   boom\n  Stack Trace:\n"
                      + "     at MyTests.T1() in /src/Tests.cs:line 7\n" + summary;

        var output = _sut.Apply(input, 1);

        output.Should().Be(_sut.Apply(without, 1)).And.Contain("    boom").And.NotContain("xUnit.net");
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(6, false)]
    [InlineData(0, true)]
    public void Apply_InterleavedAdapterLines_RenderAsTheWrappedRunDoes(int maxLines, bool showOutput)
    {
        var fixture = LoadFixture("dotnet_test_twelve_failures_interleaved.txt");
        var context = new FilterContext
        { MaxLines = maxLines, Test = new TestOptions(Names: false, ShowOutput: showOutput) };

        var output = _sut.Apply(fixture, 1, context).Output;

        output.Should().Be(_sut.Apply(AdapterLinesLast(fixture), 1, context).Output).And.NotContain("xUnit.net");
    }

    [Fact]
    public void Apply_InterleavedFixture_HasAnAdapterLineRightAfterAnErrorMessage()
    {
        var lines = LoadFixture("dotnet_test_twelve_failures_interleaved.txt").Split('\n');

        lines.Zip(lines.Skip(1)).Should().Contain(pair => pair.First == "  Error Message:"
                                                          && pair.Second.StartsWith("[xUnit.net ",
                                                              StringComparison.Ordinal));
    }

    /// <summary>The lines that are not xUnit adapter lines in their order, then the adapter lines in theirs.</summary>
    /// <param name="text">The output's text.</param>
    private static string AdapterLinesLast(string text)
    {
        var lines = text.Split('\n');
        return string.Join('\n', lines.Where(l => !l.StartsWith("[xUnit.net ", StringComparison.Ordinal))
            .Concat(lines.Where(l => l.StartsWith("[xUnit.net ", StringComparison.Ordinal))));
    }

    private static string VsTestFailure(string name, string message, int line = 1, string? output = null) =>
        $"  Failed {name} [1 ms]\n  Error Message:\n   {message}\n  Stack Trace:\n"
        + $"     at {name}() in /path/Test.cs:line {line}\n"
        + (output is null ? string.Empty : $"  Standard Output Messages:\n {output}\n")
        + "\n";

    private static string SummaryLine(int failed) =>
        $"Failed!  - Failed: {failed}, Passed: 0, Skipped: 0, Total: {failed}, Duration: 10 ms - Tests.dll\n";

    /// <summary>
    /// A VSTest run of <paramref name="count"/> failures, each <paramref name="block"/> (one failure's lines) with
    /// its test's name and source line numbered, so that no two of them share a location and group.
    /// </summary>
    /// <param name="block">One failure's lines.</param>
    /// <param name="count">How many failures.</param>
    private static string ManyFailures(string block, int count) =>
        string.Concat(Enumerable.Range(1, count).Select(i => block.Replace("Failed MyTests.", $"Failed MyTests{i}.",
            StringComparison.Ordinal).Replace("Failed XN.", $"Failed XN{i}.", StringComparison.Ordinal)
            .Replace(":line ", $":line {i}", StringComparison.Ordinal) + "\n"))
        + $"\nFailed!  - Failed: {count}, Passed: 0, Skipped: 0, Total: {count}, Duration: 1 ms - Tests.dll\n";

    /// <summary>The first failure's message line of the filtered output, without its indent.</summary>
    /// <param name="output">The filtered output.</param>
    private static string MessageLine(string output) =>
        output.Split('\n').SkipWhile(l => !l.StartsWith("FAILURES", StringComparison.Ordinal)).ElementAt(2).Trim();
}
