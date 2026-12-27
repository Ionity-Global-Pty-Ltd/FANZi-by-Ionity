using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

/// <summary>
/// Google Profile Service — "Sign in with Google" + Google Drive sync for FANZi profiles.
/// <para>
/// OAuth 2.0 for installed apps (RFC 8252): the system browser opens Google's consent page, Google redirects
/// to a one-shot loopback listener on <c>http://127.0.0.1:{free port}/</c>, and the code is exchanged with
/// PKCE (S256) + a CSRF <c>state</c>. The client comes from <see cref="GoogleOAuthConfig"/>. Tokens live in
/// %LOCALAPPDATA%\FANZI\google_token.json (per user) and are refreshed with the refresh token, so a sign-in
/// survives restarts. Profiles are stored as JSON in the Drive app-data folder (scope drive.appdata).
/// </para>
/// </summary>
public sealed class GoogleProfileService : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";
    private const string UserInfoEndpoint = "https://openidconnect.googleapis.com/v1/userinfo";
    private const string DriveUploadEndpoint = "https://www.googleapis.com/upload/drive/v3/files";
    private const string DriveListEndpoint = "https://www.googleapis.com/drive/v3/files";
    private const string Scopes = "openid email profile https://www.googleapis.com/auth/drive.appdata https://www.googleapis.com/auth/gmail.send";

    /// <summary>How long the browser consent may take before sign-in is abandoned.</summary>
    internal static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(5);

    private readonly string _tokenPath;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private GoogleToken? _token;
    private HttpListener? _listener;

    public bool IsLoggedIn => _token is not null && !string.IsNullOrEmpty(_token.AccessToken);
    public string? UserName { get; private set; }
    public string? UserEmail { get; private set; }
    public string? UserPicture { get; private set; }
    public string Status { get; private set; } = "Not signed in";

    /// <summary>The OAuth client in use (re-read on every sign-in so a newly saved google_oauth.json applies).</summary>
    public GoogleOAuthConfig Config { get; private set; }

    /// <summary>True when google_oauth.json with a client secret was found.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Config.ClientId); // v14: desktop PKCE works with the built-in client id (no client secret needed)

    public GoogleProfileService() : this(null) { }

    internal GoogleProfileService(string? tokenPath)
    {
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FANZI");
        Directory.CreateDirectory(appData);
        _tokenPath = tokenPath ?? Path.Combine(appData, "google_token.json");
        Config = GoogleOAuthConfig.Load();
        LoadSavedToken();
    }

    public async Task<bool> LoginAsync(CancellationToken ct = default)
    {
        Config = GoogleOAuthConfig.Load();

        try
        {
            Status = "Opening Google sign-in...";

            // Loopback redirect on a free port (RFC 8252 §7.3) — no fixed port to collide with.
            int port = FreeLoopbackPort();
            string redirectUri = $"http://127.0.0.1:{port}/";
            _listener = new HttpListener();
            _listener.Prefixes.Add(redirectUri);
            _listener.Start();

            string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            string state = Base64Url(RandomNumberGenerator.GetBytes(16));

            var authUrl = BuildAuthUrl(Config.ClientId, redirectUri, challenge, state);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(authUrl) { UseShellExecute = true });

            Status = "Waiting for Google sign-in in your browser...";

            // The token exchange runs BEFORE the browser page is answered, so the page shows the real outcome
            // (green "You're signed in." only when Google actually issued tokens; errors show the reason).
            GoogleToken? issued = null;
            string? loginError = null;
            var query = await WaitForCallbackAsync(async q =>
            {
                if (q.TryGetValue("error", out var error))
                {
                    loginError = error == "access_denied"
                        ? "Access was denied. While the Google Cloud app is in testing, only added test users can sign in."
                        : $"Google sign-in error: {error}";
                    return (false, loginError);
                }
                if (!q.TryGetValue("state", out var returnedState) || returnedState != state)
                {
                    loginError = "Sign-in rejected: state mismatch.";
                    return (false, loginError);
                }
                if (!q.TryGetValue("code", out var code) || string.IsNullOrEmpty(code))
                {
                    loginError = "Google did not return an authorization code.";
                    return (false, loginError);
                }

                Status = "Completing sign-in...";
                GoogleToken? tokenResult = await RequestTokenAsync(new Dictionary<string, string>
                {
                    ["code"] = code,
                    ["code_verifier"] = verifier,
                    ["redirect_uri"] = redirectUri,
                    ["grant_type"] = "authorization_code",
                }, previousRefreshToken: null, ct);
                if (tokenResult is null)
                {
                    loginError = Status;
                    return (false, Status);
                }
                issued = tokenResult;
                return (true, null);
            }, ct);

            if (query is null)
            {
                Status = "Sign-in cancelled or timed out";
                return false;
            }
            if (issued is null)
            {
                Status = loginError ?? "Sign-in was not completed";
                return false;
            }

            _token = issued;
            SaveToken();
            await FetchUserInfoAsync(ct);

            Status = $"Signed in as {UserEmail ?? UserName ?? "Google user"}";
            return true;
        }
        catch (Exception ex)
        {
            Status = $"Login failed: {ex.Message}";
            AppLog.Error("Google sign-in failed", ex);
            return false;
        }
        finally
        {
            try { _listener?.Stop(); _listener?.Close(); } catch { }
            _listener = null;
        }
    }

    /// <summary>
    /// Re-validates a saved sign-in at start-up (refreshing the access token if needed) and loads the profile.
    /// True when the user is still signed in.
    /// </summary>
    public async Task<bool> RestoreSessionAsync(CancellationToken ct = default)
    {
        if (_token is null) return false;
        await FetchUserInfoAsync(ct);
        if (_token is null || UserEmail is null)
        {
            if (_token is null) Status = "Google session expired - please sign in again";
            return false;
        }
        return true;
    }

    /// <summary>Google consent URL for the installed-app flow with PKCE (exposed for tests).</summary>
    internal static string BuildAuthUrl(string clientId, string redirectUri, string codeChallenge, string state)
        => $"{AuthEndpoint}?client_id={Uri.EscapeDataString(clientId)}" +
           $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
           "&response_type=code" +
           $"&scope={Uri.EscapeDataString(Scopes)}" +
           $"&code_challenge={codeChallenge}&code_challenge_method=S256" +
           $"&state={Uri.EscapeDataString(state)}" +
           "&access_type=offline&prompt=consent";

    public void Logout()
    {
        var token = _token;
        _token = null;
        UserName = null;
        UserEmail = null;
        UserPicture = null;
        Status = "Signed out";
        try { File.Delete(_tokenPath); } catch { }

        // Revoke server-side too (best effort, fire and forget).
        var revoke = token?.RefreshToken ?? token?.AccessToken;
        if (!string.IsNullOrEmpty(revoke))
            _ = Http.PostAsync(RevokeEndpoint, new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = revoke }))
                .ContinueWith(_ => { }, TaskScheduler.Default);
    }

    public async Task<bool> UploadProfileAsync(string profileJson, string fileName, CancellationToken ct = default)
    {
        if (!IsLoggedIn) return false;

        try
        {
            Status = $"Uploading {fileName}...";
            string? existingFileId = await FindFileAsync(fileName, ct);

            // Metadata may only name the parent on create; an update keeps the file where it is.
            object metadata = existingFileId is null
                ? new { name = fileName, parents = new[] { "appDataFolder" } }
                : new { name = fileName };

            var url = existingFileId is not null
                ? $"{DriveUploadEndpoint}/{existingFileId}?uploadType=multipart"
                : $"{DriveUploadEndpoint}?uploadType=multipart";

            using var response = await SendAuthorizedAsync(() =>
            {
                var content = new MultipartContent("related")
                {
                    new StringContent(JsonSerializer.Serialize(metadata), Encoding.UTF8, "application/json"),
                    new StringContent(profileJson, Encoding.UTF8, "application/json"),
                };
                return new HttpRequestMessage(existingFileId is not null ? HttpMethod.Patch : HttpMethod.Post, url) { Content = content };
            }, ct);

            if (response?.IsSuccessStatusCode == true)
            {
                Status = $"Uploaded {fileName} to Google Drive";
                return true;
            }

            Status = $"Upload failed: {await DescribeErrorAsync(response, ct)}";
            return false;
        }
        catch (Exception ex)
        {
            Status = $"Upload error: {ex.Message}";
            return false;
        }
    }

    public async Task<string?> DownloadProfileAsync(string fileName, CancellationToken ct = default)
    {
        if (!IsLoggedIn) return null;

        try
        {
            Status = $"Downloading {fileName}...";
            string? fileId = await FindFileAsync(fileName, ct);
            if (fileId is null)
            {
                Status = $"{fileName} not found in Google Drive";
                return null;
            }

            using var response = await SendAuthorizedAsync(
                () => new HttpRequestMessage(HttpMethod.Get, $"{DriveListEndpoint}/{fileId}?alt=media"), ct);
            if (response?.IsSuccessStatusCode == true)
            {
                var json = await response.Content.ReadAsStringAsync(ct);
                Status = $"Downloaded {fileName}";
                return json;
            }

            Status = $"Download failed: {await DescribeErrorAsync(response, ct)}";
            return null;
        }
        catch (Exception ex)
        {
            Status = $"Download error: {ex.Message}";
            return null;
        }
    }

    /// <summary>v15.4.4: deletes a file from the user's private Drive appDataFolder (Google sub-profile delete).</summary>
    public async Task<bool> DeleteCloudFileAsync(string fileName, CancellationToken ct = default)
    {
        if (!IsLoggedIn) return false;
        try
        {
            string? fileId = await FindFileAsync(fileName, ct);
            if (fileId is null) { Status = $"{fileName} not found in Google Drive"; return false; }
            using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Delete, $"{DriveListEndpoint}/{fileId}"), ct);
            if (response?.IsSuccessStatusCode == true) { Status = $"Deleted {fileName} from Google Drive"; return true; }
            Status = $"Delete failed: {await DescribeErrorAsync(response, ct)}";
            return false;
        }
        catch (Exception ex)
        {
            Status = $"Delete error: {ex.Message}";
            return false;
        }
    }

    public async Task<IReadOnlyList<string>> ListCloudProfilesAsync(CancellationToken ct = default)
    {
        if (!IsLoggedIn) return Array.Empty<string>();

        try
        {
            using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Get,
                $"{DriveListEndpoint}?spaces=appDataFolder&fields=files(id,name)&pageSize=100"), ct);
            if (response?.IsSuccessStatusCode != true) return Array.Empty<string>();

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var names = new List<string>();
            if (doc.RootElement.TryGetProperty("files", out var files))
                foreach (var file in files.EnumerateArray())
                    if (file.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } n)
                        names.Add(n);
            return names;
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    // ── Private helpers ──────────────────────────────────────────────────

    /// <summary>
    /// Waits (max <see cref="LoginTimeout"/>) for Google's redirect, lets <paramref name="exchange"/> complete the
    /// token exchange, then answers the browser tab with the ionity.co.za-themed page showing the real outcome.
    /// </summary>
    private async Task<Dictionary<string, string>?> WaitForCallbackAsync(
        Func<Dictionary<string, string>, Task<(bool Ok, string? Error)>>? exchange, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                var context = await _listener!.GetContextAsync().WaitAsync(LoginTimeout, ct);
                var query = ParseQuery(context.Request.Url?.Query);

                // Browsers also ask for /favicon.ico etc.; only the redirect carries code / error.
                bool isRedirect = query.ContainsKey("code") || query.ContainsKey("error");
                if (!isRedirect)
                {
                    try { context.Response.StatusCode = 404; context.Response.Close(); } catch { }
                    continue;
                }

                bool ok = false;
                string? detail = query.TryGetValue("error", out var err) ? err : null;
                if (exchange is not null)
                {
                    try
                    {
                        (ok, detail) = await exchange(query);
                    }
                    catch (OperationCanceledException)
                    {
                        ok = false;
                        detail = "Sign-in was cancelled.";
                    }
                    catch (Exception ex)
                    {
                        ok = false;
                        detail = ex.Message;
                        AppLog.Warn("Google sign-in exchange failed", ex);
                    }
                }
                else ok = query.ContainsKey("code");

                string html = BuildCallbackPage(ok, ok ? null : detail);
                try
                {
                    byte[] buffer = Encoding.UTF8.GetBytes(html);
                    context.Response.StatusCode = 200;
                    context.Response.ContentType = "text/html; charset=utf-8";
                    context.Response.ContentLength64 = buffer.Length;
                    await context.Response.OutputStream.WriteAsync(buffer, CancellationToken.None);
                    context.Response.OutputStream.Close();
                }
                catch (Exception ex) { AppLog.Warn("Google sign-in page could not be sent", ex); }
                return query;
            }
        }
        catch (TimeoutException) { return null; }
        catch (OperationCanceledException) { return null; }
        catch (HttpListenerException) { return null; }
        catch (ObjectDisposedException) { return null; }
    }

    /// <summary>Where the browser lands when it cannot close itself (ionity.co.za, the Ionity Global home page).</summary>
    internal const string IonityHomeUrl = "https://ionity.co.za/?from=fanzi";

    /// <summary>
    /// The page Google's loopback redirect shows in the browser, themed like ionity.co.za: #07080D dark canvas,
    /// grid + glow, Space Grotesk / Inter / JetBrains Mono, blue #0079E3 → cyan #00D2FF → violet #7A5CFF gradient.
    /// Shows the real sign-in outcome, a Google pill button, "click here to close", auto-closes after ~0.9 s and
    /// auto-redirects to <see cref="IonityHomeUrl"/> when the browser refuses window.close().
    /// </summary>
    internal static string BuildCallbackPage(bool ok, string? detail = null)
    {
        string safeDetail = WebUtility.HtmlEncode(detail ?? string.Empty);
        string mark = ok
            ? "<svg width='32' height='32' viewBox='0 0 24 24' fill='none' stroke='#fff' stroke-width='2.8' stroke-linecap='round' stroke-linejoin='round' aria-hidden='true'><path d='M4 12.5l5 5L20 6.5'/></svg>"
            : "<svg width='28' height='28' viewBox='0 0 24 24' fill='none' stroke='#fff' stroke-width='2.8' stroke-linecap='round' aria-hidden='true'><path d='M6 6l12 12M18 6L6 18'/></svg>";
        string heading = ok ? "You're <span>signed in</span>." : "Sign-in <span>wasn't</span> completed.";
        string tag = ok
            ? "Google is connected to FANZi. This window closes itself and returns you to the app<span class='dots' aria-hidden='true'><i></i><i></i><i></i></span>"
            : "Return to FANZi and press Sign in with Google again.";
        string button = ok ? "Signed in with Google - close this window" : "Close this window";
        string detailHtml = safeDetail.Length > 0 ? "<p class='detail'>" + safeDetail + "</p>" : "";
        string hint = ok
            ? "Closing automatically… or <a href=\"#\" onclick=\"closeWindow();return false;\">click here to close</a> · auto-redirects to ionity.co.za"
            : "You can <a href=\"#\" onclick=\"closeWindow();return false;\">click here to close</a> · auto-redirects to ionity.co.za";

        const string template = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="theme-color" content="#07080D">
<title>FANZi IO-nity · Google sign-in</title>
<link rel="preconnect" href="https://fonts.googleapis.com">
<link rel="preconnect" href="https://fonts.gstatic.com" crossorigin>
<link href="https://fonts.googleapis.com/css2?family=Space+Grotesk:wght@500;700&family=Inter:wght@400;500;600&family=JetBrains+Mono:wght@400;600&display=swap" rel="stylesheet">
<style>
  :root{--bg:#07080D;--bg2:#0A0B12;--ink:#EEF2FB;--soft:#A9B4C8;--muted:#7C879C;--blue:#0079E3;--cyan:#00D2FF;--violet:#7A5CFF;--amber:#FFB23E;--line:#1E2636;--grad:linear-gradient(120deg,#0079E3,#00D2FF 52%,#7A5CFF)}
  *{box-sizing:border-box}
  html,body{height:100%;margin:0}
  body{font-family:'Inter',system-ui,-apple-system,'Segoe UI',sans-serif;color:var(--ink);background:var(--bg);display:grid;place-items:center;padding:24px;overflow:hidden;color-scheme:dark;-webkit-font-smoothing:antialiased}
  .grid{position:fixed;inset:0;z-index:0;pointer-events:none;background-image:linear-gradient(rgba(0,210,255,.055) 1px,transparent 1px),linear-gradient(90deg,rgba(0,210,255,.055) 1px,transparent 1px);background-size:64px 64px;-webkit-mask-image:radial-gradient(ellipse at 50% 40%,#000 18%,transparent 78%);mask-image:radial-gradient(ellipse at 50% 40%,#000 18%,transparent 78%)}
  .glow{position:fixed;border-radius:50%;filter:blur(90px);pointer-events:none;z-index:0}
  .glow.a{width:min(600px,96vw);height:360px;left:50%;top:24%;transform:translate(-50%,-50%);background:radial-gradient(closest-side,rgba(0,121,227,.42),rgba(0,210,255,.16) 55%,transparent)}
  .glow.b{width:420px;height:420px;right:-140px;bottom:-180px;background:radial-gradient(closest-side,rgba(122,92,255,.30),transparent)}
  .brand{position:fixed;top:22px;left:26px;z-index:2;display:flex;flex-direction:column;gap:6px;text-decoration:none;color:inherit}
  .brand .wm{font-family:'Space Grotesk',sans-serif;font-weight:700;font-size:24px;letter-spacing:4px;line-height:1;background:var(--grad);-webkit-background-clip:text;background-clip:text;color:transparent}
  .brand .sub{font-family:'JetBrains Mono',monospace;font-size:10px;letter-spacing:2.2px;text-transform:uppercase;color:var(--muted)}
  .brand .sub b{color:var(--cyan);font-weight:600}
  main{position:relative;z-index:1;width:min(640px,100%);text-align:center;display:flex;flex-direction:column;align-items:center;gap:13px;animation:rise .85s cubic-bezier(.2,.8,.2,1) both}
  @keyframes rise{from{opacity:0;transform:translateY(16px)}to{opacity:1;transform:none}}
  .pill{display:inline-flex;align-items:center;gap:8px;font-family:'JetBrains Mono',monospace;font-size:10.5px;letter-spacing:2px;text-transform:uppercase;color:#9FD8FF;border:1px solid #1E3557;background:#0A1220;border-radius:999px;padding:7px 14px}
  .pill .dot{width:6px;height:6px;border-radius:50%;background:var(--cyan);box-shadow:0 0 10px var(--cyan)}
  .mark{width:70px;height:70px;border-radius:22px;display:grid;place-items:center;background:var(--grad);box-shadow:0 14px 40px rgba(0,121,227,.42), inset 0 0 0 1px rgba(255,255,255,.12)}
  .mark.err{background:linear-gradient(135deg,#D64545,#FF8A3C);box-shadow:0 14px 40px rgba(214,69,69,.32)}
  h1{margin:4px 0 0;font-family:'Space Grotesk',sans-serif;font-size:clamp(34px,6.2vw,56px);line-height:1.04;font-weight:700;letter-spacing:-1.4px;color:var(--ink)}
  h1 span{background:var(--grad);-webkit-background-clip:text;background-clip:text;color:transparent}
  .tag{margin:0;font-size:16.5px;line-height:1.55;color:var(--soft);max-width:48ch}
  .detail{margin:2px 0 0;font-family:'JetBrains Mono',monospace;font-size:12.5px;color:var(--amber);max-width:520px;overflow-wrap:anywhere;border:1px solid #3A2E14;background:#171206;border-radius:10px;padding:10px 14px}
  .btn-google{margin-top:12px;display:inline-flex;align-items:center;gap:12px;padding:13px 26px;border-radius:999px;border:1px solid rgba(255,255,255,.22);background:var(--grad);color:#fff;font-family:inherit;font-weight:600;font-size:15px;cursor:pointer;box-shadow:0 10px 34px rgba(0,210,255,.32), inset 0 1px 0 rgba(255,255,255,.25);transition:transform .15s, box-shadow .2s}
  .btn-google:hover{transform:translateY(-2px);box-shadow:0 14px 44px rgba(0,210,255,.5), inset 0 1px 0 rgba(255,255,255,.3)}
  .btn-google .g{background:#fff;border-radius:50%;width:24px;height:24px;display:grid;place-items:center;flex:none}
  .dots{display:inline-flex;gap:3px;margin-left:6px;vertical-align:middle}
  .dots i{width:3px;height:15px;border-radius:2px;background:var(--cyan);display:inline-block;animation:dot 1.1s ease-in-out infinite}
  .dots i:nth-child(2){animation-delay:.15s}.dots i:nth-child(3){animation-delay:.3s}
  @keyframes dot{0%,100%{transform:scaleY(.45);opacity:.35}50%{transform:scaleY(1);opacity:1}}
  @media (prefers-reduced-motion:reduce){main{animation:none}.dots i{animation:none;opacity:.6}}
  .hint{margin:4px 0 0;font-size:12.5px;color:var(--muted)}
  .hint a{color:var(--cyan);text-decoration:none;border-bottom:1px solid rgba(0,210,255,.35)}
  .foot{position:fixed;left:0;right:0;bottom:16px;text-align:center;font-family:'JetBrains Mono',monospace;font-size:10.5px;letter-spacing:1.1px;color:#5E6A80;z-index:1;padding:0 16px;line-height:1.7}
  .foot b{color:#9FD8FF;font-weight:600}
  .foot a{color:#8A96AC;text-decoration:none}
</style>
</head>
<body>
<div class="grid"></div><div class="glow a"></div><div class="glow b"></div>
<a class="brand" href="https://ionity.co.za/" aria-label="Ionity Global">
  <span class="wm">IONITY</span>
  <span class="sub">FANZi IO-nity <b>·</b> Native-AI · Fan Control · Telemetry</span>
</a>
<main>
  <span class="pill"><span class="dot"></span>GOOGLE SIGN-IN</span>
  <div class="mark __MARK_CLASS__" aria-hidden="true">__MARK__</div>
  <h1>__HEADING__</h1>
  <p class="tag">__TAG__</p>
  __DETAIL__
  <button class="btn-google" type="button" onclick="closeWindow()">
    <span class="g"><svg width="17" height="17" viewBox="0 0 48 48" aria-hidden="true"><path fill="#FFC107" d="M43.6 20.5H42V20H24v8h11.3C33.7 32.7 29.2 36 24 36c-6.6 0-12-5.4-12-12s5.4-12 12-12c3.1 0 5.9 1.2 8 3.1l5.7-5.7C34.1 6.1 29.3 4 24 4 12.9 4 4 12.9 4 24s8.9 20 20 20 20-8.9 20-20c0-1.3-.1-2.4-.4-3.5z"/><path fill="#FF3D00" d="M6.3 14.7l6.6 4.8C14.7 15.1 19 12 24 12c3.1 0 5.9 1.2 8 3.1l5.7-5.7C34.1 6.1 29.3 4 24 4 16.3 4 9.7 8.3 6.3 14.7z"/><path fill="#4CAF50" d="M24 44c5.2 0 9.9-2 13.4-5.2l-6.2-5.2C29.2 35.1 26.7 36 24 36c-5.2 0-9.6-3.3-11.3-7.9l-6.5 5C9.5 39.6 16.2 44 24 44z"/><path fill="#1976D2" d="M43.6 20.5H42V20H24v8h11.3c-.8 2.2-2.2 4.2-4.1 5.6l6.2 5.2C37 39.2 44 34 44 24c0-1.3-.1-2.4-.4-3.5z"/></svg></span>
    <span>__BUTTON__</span>
  </button>
  <p class="hint">__HINT__</p>
</main>
<div class="foot">© 2018–2026 Ionity Global (Pty) Ltd · Policy 986 AED · <b>BUILDING TOMORROW, TODAY</b> · <a href="https://ionity.co.za/">ionity.co.za</a></div>
<script>
  var IONITY_HOME = '__IONITY_URL__';
  function closeWindow() {
    try { window.close(); } catch (e) { }
    setTimeout(function () { try { window.location.replace(IONITY_HOME); } catch (e) { } }, 450);
  }
  // Auto-close when the browser allows it; otherwise auto-redirect to ionity.co.za.
  setTimeout(function () { try { window.close(); } catch (e) { } }, __AUTO_CLOSE_MS__);
  setTimeout(function () { try { window.location.replace(IONITY_HOME); } catch (e) { } }, __AUTO_REDIRECT_MS__);
</script>
</body>
</html>
""";

        return template
            .Replace("__MARK_CLASS__", ok ? "" : "err")
            .Replace("__MARK__", mark)
            .Replace("__HEADING__", heading)
            .Replace("__TAG__", tag)
            .Replace("__DETAIL__", detailHtml)
            .Replace("__BUTTON__", button)
            .Replace("__HINT__", hint)
            .Replace("__IONITY_URL__", IonityHomeUrl)
            .Replace("__AUTO_CLOSE_MS__", ok ? "900" : "0")
            .Replace("__AUTO_REDIRECT_MS__", ok ? "2600" : "9000");
    }

    /// <summary>Turns raw Google token-endpoint errors into a short, actionable FANZi message (null = keep raw).</summary>
    internal static string? FriendlyTokenError(string? error)
    {
        string text = error ?? string.Empty;
        if (text.Contains("client_secret is missing", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("invalid_client", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("unauthorized_client", StringComparison.OrdinalIgnoreCase))
            return "Google needs the desktop client secret. Open Settings -> Cloud Sync -> Import OAuth and pick the google_oauth.json downloaded from Google Cloud Console (project fanzi-io-nity -> Credentials -> FANZi IO-nity Desktop).";
        if (text.Contains("redirect_uri_mismatch", StringComparison.OrdinalIgnoreCase))
            return "Google rejected the loopback redirect - the OAuth client must be a Desktop app client (not Web).";
        if (text.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase))
            return "Google sign-in expired or was already used - please press Sign in with Google again.";
        return null;
    }

    /// <summary>
    /// POSTs a token request (code exchange or refresh). Returns null and sets <see cref="Status"/> with Google's
    /// error description on failure. A refresh response carries no new refresh token, so the old one is kept.
    /// </summary>
    private async Task<GoogleToken?> RequestTokenAsync(Dictionary<string, string> form, string? previousRefreshToken, CancellationToken ct)
    {
        form["client_id"] = Config.ClientId;
        if (Config.HasSecret) form["client_secret"] = Config.ClientSecret!;

        using var response = await Http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(form), ct);
        var json = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            string raw = DescribeError(json, response.StatusCode);
            Status = FriendlyTokenError(raw) ?? $"Google token error: {raw}";
            AppLog.Warn($"Google token error: {raw}");
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        return new GoogleToken(
            root.GetProperty("access_token").GetString() ?? "",
            root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : previousRefreshToken,
            root.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600,
            DateTimeOffset.UtcNow);
    }

    /// <summary>Returns a valid access token, refreshing it (once, serialized) when it is about to expire.</summary>
    private async Task<string?> EnsureAccessTokenAsync(CancellationToken ct, bool forceRefresh = false)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            var token = _token;
            if (token is null) return null;
            if (!forceRefresh && !token.IsExpired) return token.AccessToken;
            if (string.IsNullOrEmpty(token.RefreshToken))
            {
                Status = "Google session expired - please sign in again";
                return null;
            }

            var refreshed = await RequestTokenAsync(new Dictionary<string, string>
            {
                ["refresh_token"] = token.RefreshToken!,
                ["grant_type"] = "refresh_token",
            }, token.RefreshToken, ct);
            if (refreshed is null)
            {
                // invalid_grant = revoked / expired refresh token (7 days while the app is in testing).
                if (Status.Contains("invalid_grant", StringComparison.Ordinal))
                {
                    _token = null;
                    try { File.Delete(_tokenPath); } catch { }
                    Status = "Google session expired - please sign in again";
                }
                return null;
            }

            _token = refreshed;
            SaveToken();
            return refreshed.AccessToken;
        }
        finally { _tokenLock.Release(); }
    }

    /// <summary>Sends an authorized request; on 401 refreshes the token once and retries.</summary>
    private async Task<HttpResponseMessage?> SendAuthorizedAsync(Func<HttpRequestMessage> makeRequest, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var access = await EnsureAccessTokenAsync(ct, forceRefresh: attempt > 0);
            if (access is null) return null;
            var request = makeRequest();
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", access);
            var response = await Http.SendAsync(request, ct);
            if (response.StatusCode != HttpStatusCode.Unauthorized || attempt > 0) return response;
            response.Dispose();
        }
        return null;
    }

    private static async Task<string> DescribeErrorAsync(HttpResponseMessage? response, CancellationToken ct)
    {
        if (response is null) return "not signed in";
        string body = "";
        try { body = await response.Content.ReadAsStringAsync(ct); } catch { }
        return DescribeError(body, response.StatusCode);
    }

    /// <summary>"error: error_description" from a Google error body, else the HTTP status (exposed for tests).</summary>
    internal static string DescribeError(string? body, HttpStatusCode status)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(body))
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out var err))
                {
                    if (err.ValueKind == JsonValueKind.String)
                    {
                        var desc = root.TryGetProperty("error_description", out var d) ? d.GetString() : null;
                        return string.IsNullOrEmpty(desc) ? err.GetString()! : $"{err.GetString()}: {desc}";
                    }
                    if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m))
                        return m.GetString() ?? status.ToString();
                }
            }
        }
        catch (JsonException) { }
        return $"{(int)status} {status}";
    }

    private async Task FetchUserInfoAsync(CancellationToken ct)
    {
        try
        {
            using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Get, UserInfoEndpoint), ct);
            if (response?.IsSuccessStatusCode != true) return;

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            UserName = root.TryGetProperty("name", out var n) ? n.GetString() : null;
            UserEmail = root.TryGetProperty("email", out var e) ? e.GetString() : null;
            UserPicture = root.TryGetProperty("picture", out var p) ? p.GetString() : null;
            if (UserEmail is not null) Status = $"Signed in as {UserEmail}";
        }
        catch (Exception ex) { AppLog.Warn("Google user info failed", ex); }
    }

    private async Task<string?> FindFileAsync(string fileName, CancellationToken ct)
    {
        try
        {
            var escaped = fileName.Replace("\\", "\\\\").Replace("'", "\\'");
            var query = Uri.EscapeDataString($"name='{escaped}' and trashed=false");
            using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Get,
                $"{DriveListEndpoint}?spaces=appDataFolder&q={query}&fields=files(id,name)"), ct);
            if (response?.IsSuccessStatusCode != true) return null;

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("files", out var files) && files.GetArrayLength() > 0)
                return files[0].GetProperty("id").GetString();
        }
        catch { }

        return null;
    }

    private void LoadSavedToken()
    {
        try
        {
            if (!File.Exists(_tokenPath)) return;
            _token = JsonSerializer.Deserialize<GoogleToken>(File.ReadAllText(_tokenPath));
            if (_token is null || string.IsNullOrEmpty(_token.AccessToken)) { _token = null; return; }

            // Expired access tokens are kept: the refresh token renews them on first use (RestoreSessionAsync).
            Status = "Restoring Google session...";
        }
        catch { _token = null; }
    }

    private void SaveToken()
    {
        try
        {
            if (_token is null) return;
            File.WriteAllText(_tokenPath, JsonSerializer.Serialize(_token));
        }
        catch (Exception ex) { AppLog.Warn("Saving Google token failed", ex); }
    }

    private static int FreeLoopbackPort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    internal static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static Dictionary<string, string> ParseQuery(string? query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(query)) return result;
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            result[Uri.UnescapeDataString(kv[0])] = kv.Length == 2 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
        }
        return result;
    }


    /// <summary>v14: sends an e-mail through the signed-in Google account (Gmail API, gmail.send scope).</summary>
    public async Task<(bool Ok, string Message)> SendEmailAsync(string subject, string body, CancellationToken ct = default)
    {
        if (!IsLoggedIn || string.IsNullOrWhiteSpace(UserEmail)) return (false, "Connect your Google account first.");
        string? token = await EnsureAccessTokenAsync(ct);
        if (string.IsNullOrEmpty(token)) return (false, "Google session expired — sign in again.");
        try
        {
            string raw = $"From: {UserEmail}\r\nTo: {UserEmail}\r\nSubject: {subject}\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=UTF-8\r\n\r\n{body}";
            string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://gmail.googleapis.com/gmail/v1/users/me/messages/send");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            req.Content = new StringContent(JsonSerializer.Serialize(new { raw = b64 }), Encoding.UTF8, "application/json");
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return (false, $"Gmail send failed ({(int)resp.StatusCode}): {await resp.Content.ReadAsStringAsync(ct)}");
            return (true, $"E-mail sent to {UserEmail}.");
        }
        catch (Exception ex) { return (false, "Gmail send failed: " + ex.Message); }
    }
    public void Dispose()
    {
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _tokenLock.Dispose();
    }
}

/// <summary>Persisted OAuth tokens (property names are the on-disk format).</summary>
internal sealed record GoogleToken(string AccessToken, string? RefreshToken, int ExpiresIn, DateTimeOffset CreatedAt)
{
    /// <summary>Expired, or within a minute of expiring.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsExpired => DateTimeOffset.UtcNow >= CreatedAt.AddSeconds(ExpiresIn - 60);
}
