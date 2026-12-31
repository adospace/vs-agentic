using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VsAgentic.Plugins.Gmail;

/// <summary>
/// Google sign-in for an installed app: the browser opens Google's consent page,
/// which sends the code back to a one-off listener on 127.0.0.1 (loopback
/// redirect, with PKCE). The refresh token is kept encrypted with DPAPI for the
/// current Windows user, in the plugin's data folder.
///
/// The OAuth client is the user's own: a "Desktop app" client from the Google
/// Cloud console, saved as <c>client_secret.json</c> in the data folder. A
/// desktop client's secret is not secret (Google says so); it is not shipped
/// with the plugin only so that each user's consent screen and quota are theirs.
/// </summary>
internal sealed class GoogleAuth
{
    public const string Scope = "https://www.googleapis.com/auth/gmail.readonly";
    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("VsAgentic.Plugins.Gmail/1");

    private readonly HttpClient _http;
    private string? _accessToken;
    private DateTime _expiresUtc;

    public GoogleAuth(string dataFolder, HttpClient http)
    {
        DataFolder = dataFolder;
        _http = http;
    }

    public string DataFolder { get; }
    public string ClientFile => Path.Combine(DataFolder, "client_secret.json");
    private string TokenFile => Path.Combine(DataFolder, "token.dat");

    public bool HasClient => File.Exists(ClientFile);
    public bool IsSignedIn => File.Exists(TokenFile);

    public string MissingClientMessage =>
        "No Google OAuth client yet. In the Google Cloud console, enable the Gmail API, create an OAuth client " +
        "of type Desktop app, download its JSON and save it as " + ClientFile + " (Open data folder). " +
        "While the app is in testing, add your account as a test user.";

    /// <summary>Opens the browser and waits for the user to allow access. Returns the new access token.</summary>
    public async Task<string> SignInAsync(TimeSpan timeout)
    {
        var (clientId, clientSecret) = ReadClient();

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var redirect = $"http://127.0.0.1:{port}/";
            var verifier = RandomUrlSafe(48);
            var state = RandomUrlSafe(16);
            var challenge = Base64Url(Sha256(Encoding.ASCII.GetBytes(verifier)));

            var url = AuthEndpoint
                + "?client_id=" + Uri.EscapeDataString(clientId)
                + "&redirect_uri=" + Uri.EscapeDataString(redirect)
                + "&response_type=code"
                + "&scope=" + Uri.EscapeDataString(Scope)
                + "&code_challenge=" + challenge
                + "&code_challenge_method=S256"
                + "&state=" + state
                + "&access_type=offline"
                + "&prompt=consent";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

            var code = await WaitForCodeAsync(listener, state, timeout).ConfigureAwait(false);

            var token = await PostTokenAsync(new Dictionary<string, string>
            {
                ["code"] = code,
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["redirect_uri"] = redirect,
                ["grant_type"] = "authorization_code",
                ["code_verifier"] = verifier,
            }).ConfigureAwait(false);

            if (token.RefreshToken is null)
                throw new InvalidOperationException("Google did not return a refresh token. Remove the app's access at myaccount.google.com/permissions and sign in again.");

            _accessToken = token.AccessToken;
            _expiresUtc = token.ExpiresUtc;
            SaveRefreshToken(token.RefreshToken);
            return token.AccessToken;
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>Forgets the sign-in here and asks Google to revoke it.</summary>
    public async Task SignOutAsync()
    {
        var refresh = ReadRefreshToken();
        if (File.Exists(TokenFile)) File.Delete(TokenFile);
        _accessToken = null;
        if (refresh is null) return;
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refresh });
            using var _ = await _http.PostAsync(RevokeEndpoint, content).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            // Signed out here either way; the grant also ends unused after six months.
        }
    }

    /// <summary>A valid access token, refreshed when it is about to run out.</summary>
    public async Task<string> GetAccessTokenAsync(bool forceRefresh = false)
    {
        if (!forceRefresh && _accessToken is not null && DateTime.UtcNow < _expiresUtc.AddMinutes(-2))
            return _accessToken;

        var refresh = ReadRefreshToken() ?? throw new NotSignedInException();
        var (clientId, clientSecret) = ReadClient();
        TokenResponse token;
        try
        {
            token = await PostTokenAsync(new Dictionary<string, string>
            {
                ["refresh_token"] = refresh,
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["grant_type"] = "refresh_token",
            }).ConfigureAwait(false);
        }
        catch (GoogleException ex) when (ex.Code == "invalid_grant")
        {
            // Revoked, expired, or the password changed: a new sign-in is needed.
            if (File.Exists(TokenFile)) File.Delete(TokenFile);
            throw new NotSignedInException();
        }

        _accessToken = token.AccessToken;
        _expiresUtc = token.ExpiresUtc;
        return token.AccessToken;
    }

    private (string Id, string Secret) ReadClient()
    {
        if (!HasClient) throw new InvalidOperationException(MissingClientMessage);
        using var doc = JsonDocument.Parse(File.ReadAllText(ClientFile));
        var root = doc.RootElement;
        // The console's download wraps the client in "installed"; a hand-written file may not.
        var client = root.TryGetProperty("installed", out var installed) ? installed : root;
        var id = client.TryGetProperty("client_id", out var i) ? i.GetString() : null;
        var secret = client.TryGetProperty("client_secret", out var s) ? s.GetString() : null;
        if (string.IsNullOrEmpty(id))
            throw new InvalidOperationException(ClientFile + " has no client_id. Download the JSON of a Desktop app client.");
        return (id!, secret ?? "");
    }

    private static async Task<string> WaitForCodeAsync(TcpListener listener, string state, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero) throw new TimeoutException("No answer from the browser in time. Try Sign in again.");

            var accept = listener.AcceptTcpClientAsync();
            if (await Task.WhenAny(accept, Task.Delay(remaining)).ConfigureAwait(false) != accept)
                throw new TimeoutException("No answer from the browser in time. Try Sign in again.");

            using var client = await accept.ConfigureAwait(false);
            using var stream = client.GetStream();
            var requestLine = await ReadRequestLineAsync(stream).ConfigureAwait(false);
            var query = ParseQuery(requestLine);

            // A browser may ask for /favicon.ico or preconnect; only the redirect has a state.
            if (!query.TryGetValue("state", out var gotState))
            {
                await RespondAsync(stream, 404, "").ConfigureAwait(false);
                continue;
            }
            if (gotState != state)
            {
                await RespondAsync(stream, 400, "This sign-in link is not the one VsAgentic started. Close this tab.").ConfigureAwait(false);
                continue;
            }
            if (query.TryGetValue("error", out var error))
            {
                await RespondAsync(stream, 200, "Sign-in was not completed (" + error + "). You can close this tab.").ConfigureAwait(false);
                throw new InvalidOperationException("Google sign-in was not completed: " + error);
            }
            if (!query.TryGetValue("code", out var code))
            {
                await RespondAsync(stream, 400, "Google sent no code. Close this tab and try again.").ConfigureAwait(false);
                throw new InvalidOperationException("Google sent no code.");
            }

            await RespondAsync(stream, 200, "Signed in. Gmail is now available to VsAgentic. You can close this tab.").ConfigureAwait(false);
            return code;
        }
    }

    private static async Task<string> ReadRequestLineAsync(NetworkStream stream)
    {
        var buffer = new byte[8192];
        var sb = new StringBuilder();
        stream.ReadTimeout = 10_000;
        while (sb.Length < 16_384)
        {
            var n = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
            if (n == 0) break;
            sb.Append(Encoding.ASCII.GetString(buffer, 0, n));
            if (sb.ToString().Contains("\r\n\r\n")) break;
        }
        var text = sb.ToString();
        var end = text.IndexOf("\r\n", StringComparison.Ordinal);
        return end < 0 ? text : text.Substring(0, end);
    }

    internal static Dictionary<string, string> ParseQuery(string requestLine)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var parts = requestLine.Split(' ');
        if (parts.Length < 2) return result;
        var target = parts[1];
        var q = target.IndexOf('?');
        if (q < 0) return result;
        foreach (var pair in target.Substring(q + 1).Split('&'))
        {
            var eq = pair.IndexOf('=');
            var key = Uri.UnescapeDataString((eq < 0 ? pair : pair.Substring(0, eq)).Replace('+', ' '));
            var value = eq < 0 ? "" : Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
            if (key.Length > 0) result[key] = value;
        }
        return result;
    }

    private static async Task RespondAsync(NetworkStream stream, int status, string message)
    {
        var html = "<!doctype html><meta charset=\"utf-8\"><title>VsAgentic</title>" +
                   "<body style=\"font-family:Segoe UI,sans-serif;margin:3em\"><p>" + WebUtility.HtmlEncode(message) + "</p></body>";
        var body = Encoding.UTF8.GetBytes(html);
        var reason = status switch { 200 => "OK", 400 => "Bad Request", _ => "Not Found" };
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} {reason}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
        await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
    }

    private async Task<TokenResponse> PostTokenAsync(Dictionary<string, string> form)
    {
        using var content = new FormUrlEncodedContent(form);
        using var response = await _http.PostAsync(TokenEndpoint, content).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (!response.IsSuccessStatusCode)
        {
            var code = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString()! : ((int)response.StatusCode).ToString();
            var description = root.TryGetProperty("error_description", out var d) ? d.GetString() : null;
            throw new GoogleException(code, $"Google refused the token request: {code}" + (description is null ? "" : " — " + description));
        }
        var access = root.GetProperty("access_token").GetString()!;
        var expiresIn = root.TryGetProperty("expires_in", out var ei) ? ei.GetInt32() : 3600;
        var refresh = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        return new TokenResponse(access, refresh, DateTime.UtcNow.AddSeconds(expiresIn));
    }

    private void SaveRefreshToken(string refreshToken)
    {
        Directory.CreateDirectory(DataFolder);
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(refreshToken), Entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(TokenFile, bytes);
    }

    private string? ReadRefreshToken()
    {
        if (!File.Exists(TokenFile)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException)
        {
            // Written by another Windows user or machine.
            return null;
        }
    }

    private static string RandomUrlSafe(int bytes)
    {
        var data = new byte[bytes];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
        return Base64Url(data);
    }

    private static byte[] Sha256(byte[] data)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(data);
    }

    internal static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class TokenResponse
    {
        public TokenResponse(string accessToken, string? refreshToken, DateTime expiresUtc)
        {
            AccessToken = accessToken;
            RefreshToken = refreshToken;
            ExpiresUtc = expiresUtc;
        }

        public string AccessToken { get; }
        public string? RefreshToken { get; }
        public DateTime ExpiresUtc { get; }
    }
}

internal sealed class NotSignedInException : Exception
{
    public NotSignedInException()
        : base("Not signed in to Google. Open Tools › Options › VsAgentic › Plugins and click Sign in to Google next to gmail.") { }
}

internal sealed class GoogleException : Exception
{
    public GoogleException(string code, string message) : base(message) => Code = code;
    public string Code { get; }
}
