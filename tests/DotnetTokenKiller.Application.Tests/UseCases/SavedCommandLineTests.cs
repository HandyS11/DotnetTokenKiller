using DotnetTokenKiller.Application.UseCases;
using FluentAssertions;
using Xunit;

namespace DotnetTokenKiller.Application.Tests.UseCases;

public class SavedCommandLineTests
{
    [Theory]
    [InlineData("dotnet test tests/App.Tests --no-build", "test", "tests/App.Tests|--no-build")]
    [InlineData("dotnet ef migrations add Init", "ef migrations", "add|Init")]
    [InlineData("dotnet list App.slnx package --outdated", "list package", "--outdated")]
    [InlineData("dotnet jb cleanupcode App.slnx", "jb cleanupcode", "App.slnx")]
    [InlineData("dotnet build", "build", "")]
    [InlineData("build", "build", "")]
    public void TryParse_ResolvesTheSubcommandAndItsArguments(string commandLine, string slug, string arguments)
    {
        var parsed = SavedCommandLine.TryParse(commandLine, out var command);

        parsed.Should().BeTrue();
        command.Slug.Should().Be(slug);
        command.Arguments.Should().Equal(string.IsNullOrEmpty(arguments) ? [] : arguments.Split('|'));
    }

    [Fact]
    public void TryParse_ArgumentsWithSpaces_StillResolvesTheSubcommand()
    {
        var parsed = SavedCommandLine.TryParse(
            "dotnet test --filter FullyQualifiedName~A B --no-build", out var command);

        parsed.Should().BeTrue();
        command.Slug.Should().Be("test");
        command.Arguments.Should().Equal("--filter", "FullyQualifiedName~A", "B", "--no-build");
    }

    [Theory]
    [InlineData("dotnet msbuild App.csproj")]
    [InlineData("dotnet")]
    [InlineData("")]
    [InlineData("   ")]
    public void TryParse_UnfilteredOrEmptyCommand_IsFalse(string commandLine) =>
        SavedCommandLine.TryParse(commandLine, out _).Should().BeFalse();
}
