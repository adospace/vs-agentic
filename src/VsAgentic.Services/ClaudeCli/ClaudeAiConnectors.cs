using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace VsAgentic.Services.ClaudeCli;

/// <summary>A claude.ai connector of the signed-in account, such as Gmail or Google Drive.</summary>
public sealed class ClaudeAiConnector
{
    public ClaudeAiConnector(string name, string url, string id, string status, bool enabled)
    {
        Name = name;
        Url = url;
        Id = id;
        Status = status;
        Enabled = enabled;
    }

    /// <summary>As the CLI names it, such as "claude.ai Gmail". The tools are named after it.</summary>
    public string Name { get; }
    public string Url { get; }
    public string Id { get; }

    /// <summary>The CLI's status when the list was read: connected, needs-auth, failed …</summary>
    public string Status { get; }

    public bool Enabled { get; set; }

    /// <summary>The entry for <c>--mcp-config</c>.</summary>
    public string ConfigJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "claudeai-proxy");
            w.WriteString("url", Url);
            w.WriteString("id", Id);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}

/// <summary>
/// The claude.ai connectors a chat may use.
///
/// The chat runs with <c>--strict-mcp-config</c>, so the CLI does not fetch
/// the account's connectors. It does connect one passed in our config as
/// <c>{"type":"claudeai-proxy","url":…,"id":…}</c> (measured on 2.1.351).
/// The url and id come from the CLI itself: <see cref="FetchAsync"/> starts a
/// short session without the strict flag in an empty folder and asks
/// <c>mcp_status</c>, where the connectors have <c>source: "claudeai"</c>.
/// No model turn is sent. The CLI also starts the user's own MCP servers from
/// <c>~/.claude.json</c> for that moment, as a plain <c>claude</c> would.
///
/// The user turns connectors on in the Plugins page; they are kept in
/// <c>.connectors.json</c> in the plugins folder. Only a claude.ai sign-in has
/// connectors; with an API key the list is empty. Specific to the Claude CLI,
/// unlike <see cref="Plugins.PluginCatalog"/>.
/// </summary>
public static class ClaudeAiConnectors
{
    private const string FileName = ".connectors.json";
    private const int EmptyRetries = 8;

    public static IReadOnlyList<ClaudeAiConnector> Load(string pluginsFolder)
    {
        var path = Path.Combine(pluginsFolder, FileName);
        var result = new List<ClaudeAiConnector>();
        try
        {
            if (!File.Exists(path)) return result;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("connectors", out var list) || list.ValueKind != JsonValueKind.Array) return result;
            foreach (var c in list.EnumerateArray())
            {
                if (Str(c, "name") is not { } name || Str(c, "url") is not { } url || Str(c, "id") is not { } id) continue;
                result.Add(new ClaudeAiConnector(name, url, id, Str(c, "status") ?? "",
                    c.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A broken file turns every connector off rather than on.
        }
        return result;
    }

    public static IReadOnlyList<ClaudeAiConnector> LoadEnabled(string pluginsFolder) =>
        Load(pluginsFolder).Where(c => c.Enabled).ToList();

    public static void Save(string pluginsFolder, IEnumerable<ClaudeAiConnector> connectors)
    {
        Directory.CreateDirectory(pluginsFolder);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteStartArray("connectors");
            foreach (var c in connectors)
            {
                w.WriteStartObject();
                w.WriteString("name", c.Name);
                w.WriteString("url", c.Url);
                w.WriteString("id", c.Id);
                w.WriteString("status", c.Status);
                w.WriteBoolean("enabled", c.Enabled);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        File.WriteAllBytes(Path.Combine(pluginsFolder, FileName), ms.ToArray());
    }

    /// <summary>
    /// The fresh list, with the choices from <paramref name="saved"/> kept by
    /// id. A connector no longer on the account is dropped.
    /// </summary>
    public static IReadOnlyList<ClaudeAiConnector> Merge(IReadOnlyList<ClaudeAiConnector> fresh, IReadOnlyList<ClaudeAiConnector> saved)
    {
        var on = new HashSet<string>(saved.Where(s => s.Enabled).Select(s => s.Id), StringComparer.Ordinal);
        return fresh.Select(f => new ClaudeAiConnector(f.Name, f.Url, f.Id, f.Status, on.Contains(f.Id))).ToList();
    }

    /// <summary>The connectors in a <c>mcp_status</c> response.</summary>
    internal static IReadOnlyList<ClaudeAiConnector> ParseMcpStatus(JsonElement response)
    {
        var result = new List<ClaudeAiConnector>();
        if (!response.TryGetProperty("mcpServers", out var servers) || servers.ValueKind != JsonValueKind.Array) return result;
        foreach (var s in servers.EnumerateArray())
        {
            if (Str(s, "source") != "claudeai" || !s.TryGetProperty("config", out var config)) continue;
            if (Str(config, "type") != "claudeai-proxy") continue;
            if (Str(s, "name") is not { } name || Str(config, "url") is not { } url || Str(config, "id") is not { } id) continue;
            result.Add(new ClaudeAiConnector(name, url, id, Str(s, "status") ?? "", enabled: false));
        }
        return result;
    }

    /// <summary>
    /// Asks the CLI for the account's connectors. Throws
    /// <see cref="InvalidOperationException"/> with a message for the user when
    /// the CLI does not answer.
    /// </summary>
    public static async Task<IReadOnlyList<ClaudeAiConnector>> FetchAsync(string cliPath, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var folder = Path.Combine(Path.GetTempPath(), "vsagentic-connectors-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var psi = new ProcessStartInfo
        {
            FileName = cliPath,
            Arguments = "-p --input-format stream-json --output-format stream-json --verbose",
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        ClaudeCliChatService.UseSubscriptionAuth(psi);

        using var process = new Process { StartInfo = psi };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            process.Start();
            _ = process.StandardError.ReadToEndAsync();
            var stdin = process.StandardInput;
            stdin.AutoFlush = true;

            await stdin.WriteLineAsync(Request("init", "initialize")).ConfigureAwait(false);
            var asked = 0;
            while (true)
            {
                var line = await ReadLineAsync(process.StandardOutput, cts.Token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The Claude CLI ended before it listed the connectors.");
                if (!line.StartsWith("{", StringComparison.Ordinal)) continue;

                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (Str(root, "type") != "control_response" || !root.TryGetProperty("response", out var response)) continue;
                var requestId = Str(response, "request_id");

                if (Str(response, "subtype") == "error")
                    throw new InvalidOperationException("The Claude CLI refused: " + (Str(response, "error") ?? "unknown error"));

                if (requestId == "init" || requestId?.StartsWith("status", StringComparison.Ordinal) == true && StillConnecting(response))
                {
                    // Connectors are fetched in the background after start; ask again until none is pending.
                    if (requestId != "init") await Task.Delay(1000, cts.Token).ConfigureAwait(false);
                    await stdin.WriteLineAsync(Request("status" + ++asked, "mcp_status")).ConfigureAwait(false);
                    continue;
                }

                if (requestId?.StartsWith("status", StringComparison.Ordinal) == true
                    && response.TryGetProperty("response", out var body))
                {
                    var connectors = ParseMcpStatus(body);
                    // Right after start the list may not be fetched yet: an empty
                    // answer is taken only after a few seconds of asking.
                    if (connectors.Count == 0 && asked < EmptyRetries)
                    {
                        await Task.Delay(1000, cts.Token).ConfigureAwait(false);
                        await stdin.WriteLineAsync(Request("status" + ++asked, "mcp_status")).ConfigureAwait(false);
                        continue;
                    }
                    return connectors;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException($"The Claude CLI did not list the connectors within {timeout.TotalSeconds:0} seconds.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException($"The Claude CLI could not be started ({cliPath}): {ex.Message}");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(); } catch { }
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }

    private static bool StillConnecting(JsonElement response) =>
        response.TryGetProperty("response", out var body)
        && body.TryGetProperty("mcpServers", out var servers)
        && servers.ValueKind == JsonValueKind.Array
        && servers.EnumerateArray().Any(s => Str(s, "source") == "claudeai" && Str(s, "status") == "pending");

    private static async Task<string?> ReadLineAsync(StreamReader reader, CancellationToken token)
    {
        var read = reader.ReadLineAsync();
        var done = await Task.WhenAny(read, Task.Delay(Timeout.Infinite, token)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return await read.ConfigureAwait(false);
    }

    private static string Request(string id, string subtype) =>
        "{\"type\":\"control_request\",\"request_id\":\"" + id + "\",\"request\":{\"subtype\":\"" + subtype + "\"}}";

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
