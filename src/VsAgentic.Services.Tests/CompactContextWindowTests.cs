using VsAgentic.Services.Configuration;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The value of <c>CLAUDE_CODE_AUTO_COMPACT_WINDOW</c> for the CLI process,
/// from the Compact context at option and the inherited environment.
/// </summary>
public class CompactContextWindowTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Empty_option_sets_nothing(int option)
    {
        var r = CompactContextWindow.Resolve(option, null);
        Assert.Null(r.Value);
        Assert.Null(r.Warning);
        Assert.Equal(CompactContextSource.CliDefault, r.Source);
    }

    [Theory]
    [InlineData(100000, "100000")]
    [InlineData(250000, "250000")]
    [InlineData(1000000, "1000000")]
    public void Option_in_range_is_set(int option, string expected)
    {
        var r = CompactContextWindow.Resolve(option, null);
        Assert.Equal(expected, r.Value);
        Assert.Equal(CompactContextSource.Option, r.Source);
        Assert.Null(r.Warning);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(99999)]
    [InlineData(1000001)]
    public void Option_out_of_range_sets_nothing_and_warns(int option)
    {
        var r = CompactContextWindow.Resolve(option, null);
        Assert.Null(r.Value);
        Assert.NotNull(r.Warning);
        Assert.Equal(CompactContextSource.CliDefault, r.Source);
    }

    [Fact]
    public void Empty_option_keeps_the_inherited_value()
    {
        var r = CompactContextWindow.Resolve(0, "150000");
        Assert.Null(r.Value);
        Assert.Equal(CompactContextSource.Environment, r.Source);
    }

    [Fact]
    public void Option_overrides_the_inherited_value()
    {
        var r = CompactContextWindow.Resolve(200000, "150000");
        Assert.Equal("200000", r.Value);
        Assert.Equal(CompactContextSource.Option, r.Source);
    }

    [Fact]
    public void Out_of_range_option_keeps_the_inherited_value()
    {
        var r = CompactContextWindow.Resolve(5, "150000");
        Assert.Null(r.Value);
        Assert.NotNull(r.Warning);
        Assert.Equal(CompactContextSource.Environment, r.Source);
    }

    [Fact]
    public void Describe_names_the_source()
    {
        Assert.Contains("200000", CompactContextWindow.Describe(200000, "150000"));
        Assert.Contains("150000", CompactContextWindow.Describe(0, "150000"));
        Assert.Contains("CLI default", CompactContextWindow.Describe(0, null));
    }
}
