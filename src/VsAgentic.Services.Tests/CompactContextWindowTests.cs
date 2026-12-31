using VsAgentic.Services.Configuration;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The value of <c>CLAUDE_CODE_AUTO_COMPACT_WINDOW</c> for the CLI process,
/// from the Compact context at option and the inherited environment.
/// </summary>
public class CompactContextWindowTests
{
    [Fact]
    public void Empty_option_sets_nothing()
    {
        var r = CompactContextWindow.Resolve(0, null);
        Assert.Null(r.Value);
        Assert.Null(r.Warning);
        Assert.Equal(CompactContextSource.CliDefault, r.Source);
    }

    [Fact]
    public void Negative_option_sets_nothing_and_warns()
    {
        var r = CompactContextWindow.Resolve(-5, null);
        Assert.Null(r.Value);
        Assert.NotNull(r.Warning);
        Assert.Equal(CompactContextSource.CliDefault, r.Source);
    }

    [Theory]
    [InlineData("170000", true)]
    [InlineData(" 200k ", true)]
    [InlineData("1M", true)]
    [InlineData("100000", true)]
    [InlineData("99999", false)]
    [InlineData("50k", false)]
    [InlineData("abc", false)]
    [InlineData("-200000", false)]
    [InlineData("", false)]
    public void Inherited_value_is_checked(string value, bool usable) =>
        Assert.Equal(usable, CompactContextWindow.IsUsableWindow(value));

    [Fact]
    public void Describe_flags_an_unusable_inherited_value()
    {
        Assert.Contains("may ignore it", CompactContextWindow.Describe(0, "abc"));
        Assert.DoesNotContain("may ignore it", CompactContextWindow.Describe(0, "170000"));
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
