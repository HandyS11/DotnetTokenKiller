using DotnetTokenKiller.Domain.Filters;
using FluentAssertions;
using Xunit;

namespace DotnetTokenKiller.Domain.Tests;

public class FilterContextTests
{
    [Fact]
    public void Unknown_SaysTheExitCodeWasGiven()
    {
        FilterContext.Unknown.ExitCodeGiven.Should().BeTrue();
    }
}
