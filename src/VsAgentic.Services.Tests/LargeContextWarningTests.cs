using VsAgentic.Services.Abstractions;
using Xunit;

namespace VsAgentic.Services.Tests;

public class LargeContextWarningTests
{
    private static LargeContextWarning Make(long threshold = 150_000) => new() { Threshold = threshold, FirstTurnContext = 20_000 };

    private static bool Show(LargeContextWarning w, long context,
        bool running = false, bool unattended = false, bool prompt = false) =>
        w.ShouldShow(context, running, unattended, prompt);

    [Fact]
    public void BelowThreshold_NotShown() => Assert.False(Show(Make(), 149_999));

    [Fact]
    public void AtThreshold_ShownAtTurnEnd()
    {
        var w = Make();
        Assert.False(Show(w, 182_000, running: true));
        Assert.True(Show(w, 182_000));
    }

    [Fact]
    public void NotNow_ReappearsOnlyAfterFiftyThousandMore()
    {
        var w = Make();
        Assert.True(Show(w, 160_000));
        w.Dismiss(160_000);
        Assert.False(Show(w, 160_000));
        Assert.False(Show(w, 209_999));
        Assert.True(Show(w, 210_000));
    }

    [Fact]
    public void NotNow_ForgottenAfterContextFallsBelowThreshold()
    {
        var w = Make();
        w.Dismiss(160_000);
        Assert.False(Show(w, 30_000));
        Assert.True(Show(w, 155_000));
    }

    [Fact]
    public void DisabledForChat_NeverShown()
    {
        var w = Make();
        w.DisabledForChat = true;
        Assert.False(Show(w, 400_000));
        Assert.True(w.IsLarge(400_000));
    }

    [Fact]
    public void ThresholdZero_IsOff()
    {
        var w = Make(0);
        Assert.False(Show(w, 900_000));
        Assert.False(w.IsLarge(900_000));
    }

    [Fact]
    public void RunUnattended_NotShown() => Assert.False(Show(Make(), 200_000, unattended: true));

    [Fact]
    public void PromptOpen_NotShownUntilItCloses()
    {
        var w = Make();
        Assert.False(Show(w, 200_000, prompt: true));
        Assert.True(Show(w, 200_000));
    }

    [Fact]
    public void Message_WithFactor()
    {
        var w = new LargeContextWarning { Threshold = 150_000, FirstTurnContext = 20_000 };
        Assert.Equal(
            "This chat is large (182k). Every step now re-reads all of it, so each step costs about 9\u00D7 more than at the start.",
            w.Message(182_000));
    }

    [Fact]
    public void Message_UnknownFirstTurn_OmitsFactor()
    {
        var w = new LargeContextWarning { Threshold = 150_000 };
        Assert.Null(w.Factor(182_000));
        Assert.Equal("This chat is large (182k). Every step now re-reads all of it.", w.Message(182_000));
    }

    [Fact]
    public void Factor_TooSmall_Omitted()
    {
        var w = new LargeContextWarning { Threshold = 100_000, FirstTurnContext = 100_000 };
        Assert.Null(w.Factor(140_000));
    }
}
