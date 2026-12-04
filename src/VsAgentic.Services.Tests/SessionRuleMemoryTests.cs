using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VsAgentic.Services.ClaudeCli.Permissions;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// "Allow for this session" rules outlive a restart of the CLI: the host
/// remembers them and puts them in the --settings file of the next process.
/// </summary>
public class SessionRuleMemoryTests
{
    private static readonly PermissionRule DotnetTest = new("Bash", "dotnet test:*");
    private static readonly PermissionRule Edit = new("Edit");

    private sealed class FakeBroker : IPermissionBroker
    {
        public PermissionDecision Next = PermissionDecision.Allow("{}");
        public event Action<PermissionRequest>? PermissionRequested { add { } remove { } }
        public event Action<string>? PendingCancelled { add { } remove { } }
        public event Action<string>? PendingWithdrawn { add { } remove { } }
        public Task<PermissionDecision> SubmitAsync(PermissionRequest request, CancellationToken ct) => Task.FromResult(Next);
        public void Resolve(string requestId, PermissionDecision decision) { }
        public void CancelAllPending() { }
        public void Withdraw(string requestId) { }
    }

    private static PermissionRequest Request() =>
        new("1", "Bash", JsonDocument.Parse("{\"command\":\"dotnet test\"}").RootElement, "toolu_1");

    [Fact]
    public async Task A_rule_allowed_for_the_session_is_remembered()
    {
        var memory = new SessionRuleMemory();
        var broker = new FakeBroker { Next = PermissionDecision.AllowWithRules("{}", new[] { DotnetTest }, PermissionRuleScope.Session) };

        await memory.Wrap(broker).SubmitAsync(Request(), CancellationToken.None);

        Assert.Equal(new[] { "Bash(dotnet test:*)" }, Array.ConvertAll(Arr(memory), r => r.Display));
    }

    [Fact]
    public async Task Always_allow_and_a_plain_allow_or_deny_are_not_remembered()
    {
        var memory = new SessionRuleMemory();
        var broker = new FakeBroker();
        var wrapped = memory.Wrap(broker);

        // The CLI writes "Always allow" rules to the user's settings itself.
        broker.Next = PermissionDecision.AllowWithRules("{}", new[] { DotnetTest }, PermissionRuleScope.User);
        await wrapped.SubmitAsync(Request(), CancellationToken.None);
        broker.Next = PermissionDecision.Allow("{}");
        await wrapped.SubmitAsync(Request(), CancellationToken.None);
        broker.Next = PermissionDecision.Deny("no");
        await wrapped.SubmitAsync(Request(), CancellationToken.None);

        Assert.Empty(memory.Rules);
    }

    [Fact]
    public void A_rule_granted_twice_is_kept_once()
    {
        var memory = new SessionRuleMemory();
        memory.Note(PermissionDecision.AllowWithRules("{}", new[] { DotnetTest }, PermissionRuleScope.Session));
        memory.Note(PermissionDecision.AllowWithRules("{}", new[] { DotnetTest, Edit }, PermissionRuleScope.Session));

        Assert.Equal(new[] { "Bash(dotnet test:*)", "Edit" }, Array.ConvertAll(Arr(memory), r => r.Display));
    }

    [Fact]
    public void Forget_drops_them()
    {
        var memory = new SessionRuleMemory();
        memory.Note(PermissionDecision.AllowWithRules("{}", new[] { DotnetTest }, PermissionRuleScope.Session));
        memory.Forget();
        Assert.Empty(memory.Rules);
    }

    [Fact]
    public void Without_rules_the_settings_stay_as_they_were()
    {
        Assert.Null(SessionRuleMemory.MergeIntoSettings(null, Array.Empty<PermissionRule>()));
        Assert.Equal("{\"a\":1}", SessionRuleMemory.MergeIntoSettings("{\"a\":1}", Array.Empty<PermissionRule>()));
    }

    [Fact]
    public void The_rules_go_into_permissions_allow()
    {
        var json = SessionRuleMemory.MergeIntoSettings(null, new[] { DotnetTest, Edit })!;

        using var doc = JsonDocument.Parse(json);
        var allow = doc.RootElement.GetProperty("permissions").GetProperty("allow");
        Assert.Equal("Bash(dotnet test:*)", allow[0].GetString());
        Assert.Equal("Edit", allow[1].GetString());
    }

    [Fact]
    public void The_commit_attribution_stays_next_to_them()
    {
        var json = SessionRuleMemory.MergeIntoSettings(
            "{\"attribution\":{\"commit\":\"\",\"pr\":\"\"}}", new[] { DotnetTest })!;

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("", doc.RootElement.GetProperty("attribution").GetProperty("commit").GetString());
        Assert.Equal("Bash(dotnet test:*)", doc.RootElement.GetProperty("permissions").GetProperty("allow")[0].GetString());
    }

    private static PermissionRule[] Arr(SessionRuleMemory memory)
    {
        var rules = memory.Rules;
        var result = new PermissionRule[rules.Count];
        for (var i = 0; i < rules.Count; i++) result[i] = rules[i];
        return result;
    }
}
