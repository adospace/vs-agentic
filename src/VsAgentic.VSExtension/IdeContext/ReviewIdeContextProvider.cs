using System.IO;
using System.Text.Json;
using System.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;
using VsAgentic.Services.IdeContext;

namespace VsAgentic.VSExtension.IdeContext;

/// <summary>
/// Review findings into the Error List. One instance per chat: each report
/// replaces what the same chat reported before, and disposing the chat's
/// services removes its findings.
/// </summary>
internal sealed class ReviewIdeContextProvider : IIdeContextProvider, IConversationIdeState, IDisposable
{
    private const string BuildOnlyNote =
        "The Error List is set to \"Build Only\", so the findings are hidden. Tell the user to switch " +
        "the filter to \"Build + IntelliSense\" to see them.";

    private readonly ReviewFindingsTable _table;
    private readonly ReviewPathResolver _paths;

    public IReadOnlyList<IdeTool> Tools { get; }

    public ReviewIdeContextProvider(ReviewFindingsTable table, string? workingDirectory)
    {
        _table = table;
        _paths = new ReviewPathResolver(workingDirectory);
        Tools = new[]
        {
            new IdeTool(
                ReviewTool.Name,
                "Showing the review findings in the Error List",
                "Shows code review findings in the Visual Studio Error List, where the user can sort " +
                "them and double-click one to open the file at the line. Use it whenever you review " +
                "code changes for the user. Send all findings of one review in one call: each call " +
                "replaces the findings this chat reported before. Send an empty list when the review " +
                "found nothing, so the previous findings are cleared. Paths may be absolute or " +
                "relative to the repository root or the solution folder. Lines and columns are " +
                "1-based. The result lists the findings whose file was not found; they are not shown.",
                """
                {"type":"object","required":["findings"],"properties":{
                  "findings":{"type":"array","maxItems":200,"items":{"type":"object","required":["file","line","severity","message"],"properties":{
                    "file":{"type":"string","description":"The file the finding is about."},
                    "line":{"type":"integer","minimum":1,"description":"1-based line."},
                    "column":{"type":"integer","minimum":1,"description":"1-based column. Default 1."},
                    "severity":{"type":"string","enum":["error","warning","message"],"description":"error = a bug or a security problem, warning = a likely problem, message = a suggestion."},
                    "message":{"type":"string","description":"What is wrong and what to do, in one or two sentences."},
                    "category":{"type":"string","description":"One short word for the Code column, e.g. bug, security, performance, style."}
                  }}}
                }}
                """,
                ReportAsync,
                // It reads nothing and changes no file: the findings only
                // appear in the Error List. No banner.
                isReadOnly: true),
        };
    }

    private async Task<IdeToolResult> ReportAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        if (ReviewFindingsReader.Read(arguments, _paths.Resolve) is not { } report)
            return IdeToolResult.Error("findings must be an array; send an empty array to clear the findings.");

        var findings = report.Findings
            .Select(f => new ReviewFinding(
                f.Path,
                f.Line,
                f.Column,
                f.Severity switch
                {
                    ReviewSeverity.Error => __VSERRORCATEGORY.EC_ERROR,
                    ReviewSeverity.Message => __VSERRORCATEGORY.EC_MESSAGE,
                    _ => __VSERRORCATEGORY.EC_WARNING,
                },
                f.Message,
                f.Category))
            .ToList();

        _table.Replace(this, findings);

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var otherSourcesShown = (Package.GetGlobalService(typeof(SVsErrorList)) as IErrorList)?.AreOtherErrorSourceEntriesShown;
        if (findings.Count > 0)
            ShowErrorList();
        await TaskScheduler.Default;

        return IdeToolResult.Success(JsonSerializer.Serialize(new
        {
            shown = findings.Count,
            notFound = report.NotFound,
            invalid = report.Invalid,
            truncated = report.Truncated,
            note = otherSourcesShown == false && findings.Count > 0 ? BuildOnlyNote : null,
        }));
    }

    // Shown, not activated: the user may be typing in the chat.
    private static void ShowErrorList()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (Package.GetGlobalService(typeof(SVsUIShell)) is not IVsUIShell shell) return;

        var errorList = VSConstants.StandardToolWindows.ErrorList;
        if (shell.FindToolWindow((uint)__VSFINDTOOLWIN.FTW_fForceCreate, ref errorList, out var frame) == VSConstants.S_OK)
            frame?.ShowNoActivate();
    }

    // A new conversation in the same chat window: its findings would have
    // nothing in the chat to explain them.
    public void ConversationCleared() => _table.Replace(this, Array.Empty<ReviewFinding>());

    public void Dispose() => _table.Replace(this, Array.Empty<ReviewFinding>());
}
