using System;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SidebarDiagnostics.Monitoring;

namespace SidebarDiagnostics.Monitoring.Providers
{
    public static class ProviderHelper
    {
        public static string ResolvePath(string path)
        {
            return string.IsNullOrEmpty(path) ? string.Empty : Environment.ExpandEnvironmentVariables(path);
        }

        public static bool FileExists(string path)
        {
            return File.Exists(ResolvePath(path));
        }

        // The user's "Custom path" as an existing file, or null. When it names a folder the
        // given file name(s) are looked up inside it (e.g. the folder holding auth.json).
        // Empty / whitespace / missing targets are ignored so the defaults still apply.
        public static string ResolveCustomFile(string custom, params string[] fileNames)
        {
            if (string.IsNullOrWhiteSpace(custom))
            {
                return null;
            }

            try
            {
                string path = ResolvePath(custom.Trim().Trim('"'));

                if (File.Exists(path))
                {
                    if (fileNames == null || fileNames.Length == 0) return path;
                    string fileName = Path.GetFileName(path);
                    foreach (var fn in fileNames)
                    {
                        if (string.Equals(fn, fileName, StringComparison.OrdinalIgnoreCase)) return path;
                    }
                }

                if (Directory.Exists(path))
                {
                    foreach (var name in fileNames)
                    {
                        string candidate = Path.Combine(path, name);
                        if (File.Exists(candidate)) return candidate;
                    }
                }
            }
            catch { }

            return null;
        }

        public static bool IsOnPath(string exeName)
        {
            var paths = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator);
            if (paths == null) return false;
            foreach (var path in paths)
            {
                if (File.Exists(Path.Combine(path, exeName)) || File.Exists(Path.Combine(path, exeName + ".exe")) || File.Exists(Path.Combine(path, exeName + ".cmd")))
                    return true;
            }
            return false;
        }

        public static HttpClient Client { get; set; } = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        // "time|size" of a file, or "missing"; used as a credential fingerprint
        public static string FileSignature(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return "missing";
                FileInfo _info = new FileInfo(path);
                return _info.Exists ? _info.LastWriteTimeUtc.Ticks + "|" + _info.Length : "missing";
            }
            catch
            {
                return "error";
            }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private struct CREDENTIAL
        {
            public int Flags;
            public int Type;
            public IntPtr TargetName;
            public IntPtr Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public int CredentialBlobSize;
            public IntPtr CredentialBlob;
            public int Persist;
            public int AttributeCount;
            public IntPtr Attributes;
            public IntPtr TargetAlias;
            public IntPtr UserName;
        }

        [System.Runtime.InteropServices.DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

        [System.Runtime.InteropServices.DllImport("advapi32.dll")]
        private static extern void CredFree(IntPtr buffer);

        [System.Runtime.InteropServices.DllImport("advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern bool CredEnumerate(string filter, int flags, out int count, out IntPtr credentials);

        // Generic Credential Manager entries whose target matches filter (e.g. "gh:github.com:*"),
        // newest first. Secrets stay in memory for the caller only.
        public static List<(string Target, string Secret, long Written)> CredentialManagerEntries(string filter)
        {
            var _list = new List<(string, string, long)>();
            IntPtr _ptr = IntPtr.Zero;
            try
            {
                if (!CredEnumerate(filter, 0, out int _count, out _ptr) || _ptr == IntPtr.Zero) return _list;
                for (int i = 0; i < _count; i++)
                {
                    IntPtr _item = System.Runtime.InteropServices.Marshal.ReadIntPtr(_ptr, i * IntPtr.Size);
                    CREDENTIAL _c = System.Runtime.InteropServices.Marshal.PtrToStructure<CREDENTIAL>(_item);
                    if (_c.Type != 1 || _c.CredentialBlobSize <= 0 || _c.CredentialBlob == IntPtr.Zero) continue;
                    byte[] _blob = new byte[_c.CredentialBlobSize];
                    System.Runtime.InteropServices.Marshal.Copy(_c.CredentialBlob, _blob, 0, _blob.Length);
                    // gh/copilot store UTF-8; older tools UTF-16
                    string _s = _blob.Length >= 2 && _blob[1] == 0 ? System.Text.Encoding.Unicode.GetString(_blob) : System.Text.Encoding.UTF8.GetString(_blob);
                    Array.Clear(_blob, 0, _blob.Length);
                    long _w = ((long)_c.LastWritten.dwHighDateTime << 32) | (uint)_c.LastWritten.dwLowDateTime;
                    _list.Add((System.Runtime.InteropServices.Marshal.PtrToStringUni(_c.TargetName), _s.Trim(), _w));
                }
                _list.Sort((a, b) => b.Item3.CompareTo(a.Item3));
            }
            catch { }
            finally
            {
                if (_ptr != IntPtr.Zero) CredFree(_ptr);
            }
            return _list;
        }

        // Fingerprint (write time + size + hash) of a Windows Credential Manager generic entry.
        // The secret itself is hashed in memory and never kept, logged or returned.
        public static string CredentialManagerSignature(string target)
        {
            IntPtr _ptr = IntPtr.Zero;
            try
            {
                if (!CredRead(target, 1, 0, out _ptr) || _ptr == IntPtr.Zero) return "missing";
                CREDENTIAL _cred = System.Runtime.InteropServices.Marshal.PtrToStructure<CREDENTIAL>(_ptr);
                long _written = ((long)_cred.LastWritten.dwHighDateTime << 32) | (uint)_cred.LastWritten.dwLowDateTime;
                string _hash = "0";
                if (_cred.CredentialBlobSize > 0 && _cred.CredentialBlob != IntPtr.Zero)
                {
                    byte[] _blob = new byte[_cred.CredentialBlobSize];
                    System.Runtime.InteropServices.Marshal.Copy(_cred.CredentialBlob, _blob, 0, _blob.Length);
                    _hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(_blob), 0, 8);
                    Array.Clear(_blob, 0, _blob.Length);
                }
                return _written + "|" + _cred.CredentialBlobSize + "|" + _hash;
            }
            catch
            {
                return "error";
            }
            finally
            {
                if (_ptr != IntPtr.Zero) CredFree(_ptr);
            }
        }
    }

    public class ClaudeProvider : IUsageProvider, ICredentialWatch, IAccountReader
    {
        public string Id => "AIUsage_Claude";
        public string DisplayName => "Claude Code";

        public string CustomPath { get; set; }

        public string GetExePath()
        {
            var custom = ProviderHelper.ResolveCustomFile(CustomPath, "claude.cmd", "claude.exe", "claude");
            if (custom != null) return custom;
            if (ProviderHelper.IsOnPath("claude")) return "claude";
            if (ProviderHelper.IsOnPath("claude.cmd")) return "claude.cmd";
            return null;
        }

        public async Task<bool> RunCmdAsync(string args, int timeoutSec)
        {
            var exe = GetExePath();
            if (exe == null) return false;

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    // neutral folder: never let the CLI pick up a project in SideMon's directory
                    WorkingDirectory = Path.GetTempPath()
                };
                psi.Environment.Remove("CLAUDECODE");
                psi.Environment.Remove("CLAUDE_CODE_ENTRYPOINT");

                Process process = null;
                try {
                    process = Process.Start(psi);
                } catch { return false; }
                if (process == null) return false;

                try
                {
                    process.StandardInput.Close();
                    // Drain output to prevent deadlock
                    var outTask = process.StandardOutput.ReadToEndAsync();
                    var errTask = process.StandardError.ReadToEndAsync();
                    
                    await process.WaitForExitAsync(cts.Token);
                    return process.ExitCode == 0;
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                finally
                {
                    try { if (!process.HasExited) process.Kill(true); } catch { }
                }
            }
            catch
            {
                return false;
            }
        }
        
        public long LastSeenExpiredMs = 0;
        public int AutoRenewAttempts = 0;
        public DateTimeOffset LastAutoRenewTime = DateTimeOffset.MinValue;

        // Custom path first, then CLAUDE_CONFIG_DIR (where Claude Code keeps its state when
        // it is set), then the default %USERPROFILE%\.claude. First existing file wins.
        private string FindTokenPath()
        {
            var custom = ProviderHelper.ResolveCustomFile(CustomPath, ".credentials.json");
            if (custom != null) return custom;

            try
            {
                var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    var file = Path.Combine(ProviderHelper.ResolvePath(dir.Trim().Trim('"')), ".credentials.json");
                    if (File.Exists(file)) return file;
                }
            }
            catch { }

            var def = ProviderHelper.ResolvePath(@"%USERPROFILE%\.claude\.credentials.json");
            if (File.Exists(def)) return def;

            // Claude Code signed in inside WSL (only checked while WSL is already running)
            return WslHelper.FindFile(@".claude\.credentials.json");
        }

        public bool IsInstalled()
        {
            return FindTokenPath() != null;
        }

        public UsageDetection Detect()
        {
            var tokenPath = FindTokenPath();
            if (tokenPath == null) return UsageDetection.NotInstalled;
            try
            {
                var json = File.ReadAllText(tokenPath);
                using (var doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.TryGetProperty("claudeAiOauth", out var oauth) && oauth.TryGetProperty("accessToken", out var at) && !string.IsNullOrEmpty(at.GetString()))
                    {
                        return UsageDetection.Detected;
                    }
                }
            }
            catch { }
            return UsageDetection.NotLoggedIn;
        }

        private string FindConfigJsonPath()
        {
            try
            {
                var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    var file = Path.Combine(ProviderHelper.ResolvePath(dir.Trim().Trim('"')), ".claude.json");
                    if (File.Exists(file)) return file;
                }
            }
            catch { }

            var def = ProviderHelper.ResolvePath(@"%USERPROFILE%\.claude.json");
            return File.Exists(def) ? def : null;
        }

        public string ReadAccount()
        {
            try
            {
                var path = FindConfigJsonPath();
                if (path == null) return null;
                var json = File.ReadAllText(path);
                using (var doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("oauthAccount", out var oauth)
                        && oauth.ValueKind == JsonValueKind.Object)
                    {
                        var email = UsageParsers.GetString(oauth, "emailAddress")?.Trim();
                        return string.IsNullOrEmpty(email) ? null : email;
                    }
                }
            }
            catch { }
            return null;
        }

        public string CredentialSignature()
        {
            return ProviderHelper.FileSignature(FindTokenPath()) + ";" + ProviderHelper.FileSignature(FindConfigJsonPath());
        }

        // when on, an expired token is renewed by running the Claude CLI hidden (it refreshes
        // its own OAuth token and rewrites .credentials.json); SideMon never writes the file
        public bool AutoRefresh { get; set; } = true;

        private static readonly SemaphoreSlim _refreshGate = new SemaphoreSlim(1, 1);

        private const string UsageEndpointUrl = "https://api.anthropic.com/api/oauth/usage";
        private const string MessagesFallbackUrl = "https://api.anthropic.com/v1/messages";
        private const string FallbackPrimaryModel = "claude-haiku-4-5-20251001";
        private const string FallbackSecondaryModel = "claude-3-haiku-20240307";

        public static readonly TimeSpan FallbackMinInterval = TimeSpan.FromMinutes(5);

        private DateTimeOffset _lastFallbackAttemptUtc = DateTimeOffset.MinValue;
        private int _failureLoggedInStreak = 0;

        internal static Action<string> LogWriter { get; set; } = SidebarDiagnostics.Utilities.ErrorLog.Write;
        internal HttpClient HttpClientOverride { get; set; }
        internal Func<DateTimeOffset> UtcNow { get; set; } = () => DateTimeOffset.UtcNow;

        internal static string FormatFailureLog(string endpointOutcome, TimeSpan? retryAfter, string fallbackOutcome)
        {
            string _endpoint = string.IsNullOrWhiteSpace(endpointOutcome) ? "unknown" : endpointOutcome;
            string _retryAfter = retryAfter.HasValue && retryAfter.Value > TimeSpan.Zero
                ? ((long)Math.Ceiling(retryAfter.Value.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "none";
            string _fallback = string.IsNullOrWhiteSpace(fallbackOutcome) ? "skipped" : fallbackOutcome;

            return string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "claude usage poll failed: endpoint={0} retryAfter={1} fallback={2}",
                _endpoint,
                _retryAfter,
                _fallback);
        }

        private void LogFailureOnceInStreak(string endpointOutcome, TimeSpan? retryAfter, string fallbackOutcome)
        {
            if (Interlocked.CompareExchange(ref _failureLoggedInStreak, 1, 0) == 0)
            {
                string _line = FormatFailureLog(endpointOutcome, retryAfter, fallbackOutcome);
                try { LogWriter?.Invoke(_line); }
                catch { }
            }
        }

        private HttpClient GetClient()
        {
            return HttpClientOverride ?? ProviderHelper.Client;
        }

        private static TimeSpan? ExtractRetryAfter(HttpResponseHeaders headers, DateTimeOffset now)
        {
            if (headers?.RetryAfter == null)
            {
                return null;
            }

            if (headers.RetryAfter.Delta.HasValue)
            {
                return headers.RetryAfter.Delta.Value;
            }

            if (headers.RetryAfter.Date.HasValue)
            {
                TimeSpan _delta = headers.RetryAfter.Date.Value - now;
                return _delta > TimeSpan.Zero ? _delta : TimeSpan.Zero;
            }

            return null;
        }

        private string ReadPlan(string tokenPath)
        {
            if (string.IsNullOrEmpty(tokenPath))
            {
                return null;
            }

            try
            {
                var credJson = File.ReadAllText(tokenPath);
                using (var doc = JsonDocument.Parse(credJson))
                {
                    // the plan lives inside the claudeAiOauth object (a plain label like "pro")
                    if (doc.RootElement.TryGetProperty("claudeAiOauth", out var oauthProp)
                        && oauthProp.ValueKind == JsonValueKind.Object
                        && oauthProp.TryGetProperty("subscriptionType", out var subProp)
                        && subProp.ValueKind == JsonValueKind.String)
                    {
                        var p = subProp.GetString();
                        if (!string.IsNullOrEmpty(p)) return char.ToUpper(p[0]) + p.Substring(1);
                    }
                }
            }
            catch { }

            return null;
        }

        private async Task<(UsageResult Result, string Outcome, TimeSpan? RetryAfter)> SendMessagesFallbackRequestAsync(string token, string tokenPath, string model, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, MessagesFallbackUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
            req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");

            string body = "{\"model\":\"" + model + "\",\"max_tokens\":1,\"messages\":[{\"role\":\"user\",\"content\":\".\"}]}";
            req.Content = new StringContent(body, Encoding.UTF8);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            // Read headers only; never read, store or log the response body.
            using var res = await GetClient().SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

            if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized || res.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                var rejected = UsageResult.Fail(UsageStatus.AuthExpired);
                if (await TryCliRefreshAsync(tokenPath).ConfigureAwait(false)) rejected.RetryIn = TimeSpan.FromSeconds(5);
                return (rejected, ((int)res.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture), null);
            }

            if (res.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                TimeSpan? retryAfter = ExtractRetryAfter(res.Headers, UtcNow());
                return (UsageResult.Fail(UsageStatus.RateLimited, retryAfter), "429", retryAfter);
            }

            // Read rate-limit headers even on error responses other than 401/403/429.
            var windows = UsageParsers.ParseClaudeRateLimitHeaders(res.Headers);
            if (windows.Count > 0)
            {
                return (UsageResult.Ok(windows, ReadPlan(tokenPath)), "ok", null);
            }

            return (null, ((int)res.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture), null);
        }

        private async Task<(UsageResult Result, string Outcome, TimeSpan? RetryAfter)> TryMessagesFallbackAsync(string token, string tokenPath, CancellationToken ct)
        {
            DateTimeOffset now = UtcNow();
            if (_lastFallbackAttemptUtc != DateTimeOffset.MinValue && (now - _lastFallbackAttemptUtc) < FallbackMinInterval)
            {
                return (null, "skipped", null);
            }

            _lastFallbackAttemptUtc = now;

            try
            {
                var first = await SendMessagesFallbackRequestAsync(token, tokenPath, FallbackPrimaryModel, ct).ConfigureAwait(false);
                if (first.Result != null)
                {
                    return first;
                }

                // If the primary model was rejected with 404/400 (and carried no usage headers), retry once with the newer Haiku model.
                if (first.Outcome == "404" || first.Outcome == "400")
                {
                    return await SendMessagesFallbackRequestAsync(token, tokenPath, FallbackSecondaryModel, ct).ConfigureAwait(false);
                }

                return first;
            }
            catch (Exception ex)
            {
                return (null, ex.GetType().Name, null);
            }
        }

        // reads the access token; expMs = expiresAt (ms) or null. Returns null when absent.
        private string ReadToken(string tokenPath, out long? expMs)
        {
            expMs = null;
            var json = File.ReadAllText(tokenPath);
            using (var doc = JsonDocument.Parse(json))
            {
                if (!doc.RootElement.TryGetProperty("claudeAiOauth", out var oauth) || !oauth.TryGetProperty("accessToken", out var at))
                {
                    return null;
                }

                if (oauth.TryGetProperty("expiresAt", out var exp) && exp.ValueKind == JsonValueKind.Number && exp.TryGetInt64(out long _ms))
                {
                    expMs = _ms;
                }

                return at.GetString();
            }
        }

        private static bool IsExpired(long? expMs)
        {
            return expMs.HasValue && DateTimeOffset.FromUnixTimeMilliseconds(expMs.Value) <= DateTimeOffset.UtcNow.AddSeconds(30);
        }

        // Same approach as other usage monitors: let the CLI renew its token. First the
        // no-model `claude auth status`; only if the token is still stale a minimal `claude -p .`
        // (one tiny request). Limited to 3 attempts per expired token, 10 minutes apart.
        private async Task<bool> TryCliRefreshAsync(string tokenPath)
        {
            if (!AutoRefresh || AutoRenewAttempts >= 3 || DateTimeOffset.Now - LastAutoRenewTime < TimeSpan.FromMinutes(10))
            {
                return false;
            }

            if (!await _refreshGate.WaitAsync(0).ConfigureAwait(false))
            {
                return false;
            }

            try
            {
                LastAutoRenewTime = DateTimeOffset.Now;
                AutoRenewAttempts++;

                await RunCmdAsync("auth status", 30).ConfigureAwait(false);
                ReadToken(tokenPath, out long? _exp1);
                if (!IsExpired(_exp1)) return true;

                await RunCmdAsync("-p \".\" --no-session-persistence", 90).ConfigureAwait(false);
                ReadToken(tokenPath, out long? _exp2);
                return !IsExpired(_exp2);
            }
            catch
            {
                return false;
            }
            finally
            {
                _refreshGate.Release();
            }
        }

        public async Task<UsageResult> FetchAsync(CancellationToken ct)
        {
            var tokenPath = FindTokenPath();
            if (tokenPath == null) return UsageResult.Fail(UsageStatus.NotInstalled);

            string token;
            try
            {
                token = ReadToken(tokenPath, out long? expMs);
                if (token == null) return UsageResult.Fail(UsageStatus.NotLoggedIn);

                if (IsExpired(expMs))
                {
                    if (expMs.Value != LastSeenExpiredMs) { LastSeenExpiredMs = expMs.Value; AutoRenewAttempts = 0; }

                    if (await TryCliRefreshAsync(tokenPath).ConfigureAwait(false))
                    {
                        token = ReadToken(tokenPath, out expMs);
                    }

                    if (token == null || IsExpired(expMs))
                    {
                        // keep the last values (dimmed) and look at the file again shortly
                        var stale = UsageResult.Fail(UsageStatus.AuthExpired);
                        stale.RetryIn = TimeSpan.FromSeconds(30);
                        return stale;
                    }
                }
            }
            catch
            {
                return UsageResult.Fail(UsageStatus.Error);
            }

            if (string.IsNullOrEmpty(token)) return UsageResult.Fail(UsageStatus.NotLoggedIn);

            bool endpointRateLimited = false;
            TimeSpan? endpointRetryAfter = null;
            bool shouldFallback = false;
            string endpointOutcome = null;

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, UsageEndpointUrl);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Headers.TryAddWithoutValidation("User-Agent", "claude-cli/2.1.123 (external, cli)");
                req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");

                using var res = await GetClient().SendAsync(req, ct).ConfigureAwait(false);
                if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized || res.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    LogFailureOnceInStreak(((int)res.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture), null, "skipped");
                    // rejected before its expiry (revoked/rotated): let the CLI renew it, then retry soon
                    var _rejected = UsageResult.Fail(UsageStatus.AuthExpired);
                    if (await TryCliRefreshAsync(tokenPath).ConfigureAwait(false)) _rejected.RetryIn = TimeSpan.FromSeconds(5);
                    return _rejected;
                }

                if (res.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                {
                    endpointOutcome = "429";
                    endpointRateLimited = true;
                    endpointRetryAfter = ExtractRetryAfter(res.Headers, UtcNow());
                    shouldFallback = true;
                }
                else if ((int)res.StatusCode >= 500 && (int)res.StatusCode <= 599)
                {
                    endpointOutcome = ((int)res.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    shouldFallback = true;
                }
                else if (res.IsSuccessStatusCode)
                {
                    var resJson = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    try
                    {
                        var windows = UsageParsers.ParseClaude(resJson);
                        if (windows.Count > 0)
                        {
                            Interlocked.Exchange(ref _failureLoggedInStreak, 0);
                            return UsageResult.Ok(windows, ReadPlan(tokenPath));
                        }

                        endpointOutcome = "empty";
                        shouldFallback = true;
                    }
                    catch (JsonException ex)
                    {
                        endpointOutcome = ex.GetType().Name;
                        shouldFallback = true;
                    }
                }
                else
                {
                    LogFailureOnceInStreak(((int)res.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture), null, "skipped");
                    return UsageResult.Fail(UsageStatus.Error);
                }
            }
            catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
            {
                LogFailureOnceInStreak(ex.GetType().Name, null, "skipped");
                return UsageResult.Fail(UsageStatus.Error);
            }
            catch (Exception ex)
            {
                endpointOutcome = ex.GetType().Name;
                shouldFallback = true;
            }

            string fallbackOutcome = "skipped";
            TimeSpan? fallbackRetryAfter = null;

            if (shouldFallback && !ct.IsCancellationRequested)
            {
                var fallback = await TryMessagesFallbackAsync(token, tokenPath, ct).ConfigureAwait(false);
                fallbackOutcome = fallback.Outcome;
                fallbackRetryAfter = fallback.RetryAfter;

                if (fallback.Result != null)
                {
                    LogFailureOnceInStreak(endpointOutcome, endpointRetryAfter ?? fallbackRetryAfter, fallbackOutcome);
                    return fallback.Result;
                }
            }

            LogFailureOnceInStreak(endpointOutcome, endpointRetryAfter ?? fallbackRetryAfter, fallbackOutcome);

            return endpointRateLimited
                ? UsageResult.Fail(UsageStatus.RateLimited, endpointRetryAfter)
                : UsageResult.Fail(UsageStatus.Error);
        }
    }

    public class AgyProvider : IUsageProvider, ICredentialWatch, IAccountReader
    {
        public string Id => "AIUsage_Agy";

        private const int MaxLogReadBytes = 2 * 1024 * 1024;
        private static readonly Regex EmailAfterKeyRegex = new Regex(
            @"(?i)\bemail(?:_?address)?[""'\\]*\s*[:=]\s*[""'\\]*([a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,})",
            RegexOptions.Compiled,
            TimeSpan.FromSeconds(1));

        // agy (Antigravity) keeps its login in Windows Credential Manager
        public string CredentialSignature()
        {
            // Newer Antigravity builds store the login as "gemini:antigravity-unified"; older ones
            // as "gemini:antigravity". Watch both so signing in again refreshes usage at once.
            return ProviderHelper.CredentialManagerSignature("gemini:antigravity-unified") + "|" +
                   ProviderHelper.CredentialManagerSignature("gemini:antigravity");
        }

        private static string FindLatestLogPath()
        {
            try
            {
                string logDir = ProviderHelper.ResolvePath(@"%USERPROFILE%\.gemini\antigravity-cli\log");
                if (!Directory.Exists(logDir)) return null;

                FileInfo best = null;
                foreach (string file in Directory.EnumerateFiles(logDir, "cli-*.log"))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (info.Exists && (best == null || info.LastWriteTimeUtc > best.LastWriteTimeUtc))
                        {
                            best = info;
                        }
                    }
                    catch { }
                }

                string cliLog = Path.Combine(logDir, "cli.log");
                if (File.Exists(cliLog))
                {
                    try
                    {
                        var linkInfo = new FileInfo(cliLog);
                        FileSystemInfo resolved = linkInfo.ResolveLinkTarget(true);
                        FileInfo targetInfo = resolved as FileInfo ?? linkInfo;
                        if (targetInfo.Exists && (best == null || targetInfo.LastWriteTimeUtc > best.LastWriteTimeUtc))
                        {
                            best = targetInfo;
                        }
                    }
                    catch { }
                }

                return best?.FullName;
            }
            catch
            {
                return null;
            }
        }

        public string ReadAccount()
        {
            try
            {
                string path = FindLatestLogPath();
                if (string.IsNullOrEmpty(path)) return null;

                string text;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long length = fs.Length;
                    int toRead = (int)Math.Min(length, MaxLogReadBytes);
                    if (toRead <= 0) return null;
                    if (length > MaxLogReadBytes)
                    {
                        fs.Seek(-MaxLogReadBytes, SeekOrigin.End);
                    }
                    byte[] buffer = new byte[toRead];
                    int totalRead = 0;
                    while (totalRead < toRead)
                    {
                        int n = fs.Read(buffer, totalRead, toRead - totalRead);
                        if (n <= 0) break;
                        totalRead += n;
                    }
                    text = Encoding.UTF8.GetString(buffer, 0, totalRead);
                }

                string lastEmail = null;
                foreach (Match m in EmailAfterKeyRegex.Matches(text))
                {
                    if (m.Success && m.Groups.Count > 1)
                    {
                        string val = m.Groups[1].Value.Trim();
                        if (!string.IsNullOrEmpty(val)) lastEmail = val;
                    }
                }
                return lastEmail;
            }
            catch
            {
                return null;
            }
        }
        public string DisplayName => "Gemini (agy)";

        public string CustomPath { get; set; }

        public static readonly TimeSpan ColdStartTimeout = TimeSpan.FromSeconds(120);
        public static readonly TimeSpan NormalTimeout = TimeSpan.FromSeconds(60);

        private static readonly Regex AnsiEscapeRegex = new Regex("\u001B\\[[0-9;?]*[A-Za-z]", RegexOptions.Compiled);
        private static readonly Regex NotLoggedInRegex = new Regex(
            @"(?i)\b(not\s+logged\s+in|not\s+signed\s+in|not\s+authenticated|unauthenticated|authentication\s+required|login\s+required|sign[\s-]?in|log[\s-]?in|login)\b",
            RegexOptions.Compiled,
            TimeSpan.FromSeconds(1));

        private int _coldStartPending = 1;
        private int _failureLoggedInStreak = 0;

        internal static Action<string> LogWriter { get; set; } = SidebarDiagnostics.Utilities.ErrorLog.Write;
        internal static Func<string, string> Scrubber { get; set; } = SidebarDiagnostics.ReportService.Scrub;

        internal bool IsColdStartPending => Volatile.Read(ref _coldStartPending) == 1;

        public void NotifyPowerResume()
        {
            Interlocked.Exchange(ref _coldStartPending, 1);
        }

        internal TimeSpan ConsumeRunTimeout()
        {
            return Interlocked.Exchange(ref _coldStartPending, 0) == 1 ? ColdStartTimeout : NormalTimeout;
        }

        internal static bool LooksNotLoggedIn(string stdout)
        {
            if (string.IsNullOrWhiteSpace(stdout))
            {
                return false;
            }

            try
            {
                string clean = AnsiEscapeRegex.Replace(stdout, string.Empty);
                return NotLoggedInRegex.IsMatch(clean);
            }
            catch
            {
                return false;
            }
        }

        internal static string FormatFailureLog(int exitCode, bool timedOut, int stdoutLength, string stderr)
        {
            string cleaned = string.Empty;
            if (!string.IsNullOrEmpty(stderr))
            {
                string bounded = stderr.Length > 2048 ? stderr.Substring(0, 2048) : stderr;
                try { cleaned = Scrubber != null ? Scrubber(bounded) : bounded; }
                catch { cleaned = bounded; }
                cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
                if (cleaned.Length > 160)
                {
                    cleaned = cleaned.Substring(0, 160);
                }
            }

            return string.Format(
                "agy usage poll failed: exit={0} timeout={1} stdout={2} chars, stderr: {3}",
                exitCode,
                timedOut ? "true" : "false",
                stdoutLength,
                cleaned);
        }

        private static volatile bool _useLegacyUsageCommand;

        // `agy usage --json` wraps the same tab-separated report in {"response": "..."}.
        internal static string UnwrapJsonUsage(string stdout)
        {
            if (string.IsNullOrEmpty(stdout)) return stdout;
            string trimmed = stdout.TrimStart();
            if (!trimmed.StartsWith("{", StringComparison.Ordinal)) return stdout;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(trimmed);
                if (doc.RootElement.TryGetProperty("response", out var resp) && resp.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    return resp.GetString();
                }
            }
            catch { }
            return stdout;
        }

        internal UsageResult ClassifyAndLogOutcome(int exitCode, bool timedOut, string stdout, string stderr)
        {
            if (!timedOut && !_useLegacyUsageCommand && exitCode != 0 &&
                ((stderr ?? string.Empty) + (stdout ?? string.Empty)).IndexOf("unknown", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // older agy without the `usage` subcommand: use `-p "/usage"` from the next poll on
                _useLegacyUsageCommand = true;
            }

            stdout = UnwrapJsonUsage(stdout);

            if (!timedOut)
            {
                var windows = UsageParsers.ParseAgy(stdout);
                if (windows.Count > 0)
                {
                    Interlocked.Exchange(ref _failureLoggedInStreak, 0);
                    return UsageResult.Ok(windows);
                }

                if (LooksNotLoggedIn(stdout))
                {
                    Interlocked.Exchange(ref _failureLoggedInStreak, 0);
                    return UsageResult.Fail(UsageStatus.NotLoggedIn);
                }
            }

            if (Interlocked.CompareExchange(ref _failureLoggedInStreak, 1, 0) == 0)
            {
                string line = FormatFailureLog(exitCode, timedOut, stdout != null ? stdout.Length : 0, stderr);
                try { LogWriter?.Invoke(line); }
                catch { }
            }

            return UsageResult.Fail(UsageStatus.Error);
        }

        private string GetExePath()
        {
            var custom = ProviderHelper.ResolveCustomFile(CustomPath, "agy.exe", "agy.cmd");
            if (custom != null) return custom;
            var localPath = ProviderHelper.ResolvePath(@"%LOCALAPPDATA%\agy\bin\agy.exe");
            if (File.Exists(localPath)) return localPath;
            if (ProviderHelper.IsOnPath("agy")) return "agy";
            return null;
        }

        public bool IsInstalled()
        {
            return GetExePath() != null;
        }

        public UsageDetection Detect()
        {
            return IsInstalled() ? UsageDetection.Detected : UsageDetection.NotInstalled;
        }

        public async Task<UsageResult> FetchAsync(CancellationToken ct)
        {
            var exe = GetExePath();
            if (exe == null) return UsageResult.Fail(UsageStatus.NotInstalled);

            TimeSpan runTimeout = ConsumeRunTimeout();

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(runTimeout);

                // agy 1.5.22+ has the documented, script-friendly `agy usage --json` (no model
                // session, answers in seconds). Older builds only understand `-p "/usage"`.
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = _useLegacyUsageCommand ? "-p \"/usage\"" : "usage --json",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetTempPath()
                };
                // never let a background usage read start a CLI self-update or open a login browser
                psi.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
                psi.Environment["BROWSER"] = "none";

                Process process;
                try
                {
                    process = Process.Start(psi);
                }
                catch (Exception ex)
                {
                    return ClassifyAndLogOutcome(-1, false, string.Empty, ex.GetType().Name + ": " + ex.Message);
                }

                if (process == null)
                {
                    return ClassifyAndLogOutcome(-1, false, string.Empty, "process could not start");
                }

                string output = string.Empty;
                string stderr = string.Empty;
                int exitCode = -1;

                using (process)
                {
                    Task<string> outputTask = null;
                    Task<string> errorTask = null;
                    try
                    {
                        process.StandardInput.Close();
                        errorTask = process.StandardError.ReadToEndAsync();
                        outputTask = process.StandardOutput.ReadToEndAsync();
                        await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                        exitCode = process.ExitCode;
                        output = await outputTask.ConfigureAwait(false);
                        stderr = await errorTask.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        try { if (!process.HasExited) process.Kill(true); } catch { }
                        try
                        {
                            if (outputTask != null) output = await outputTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                        }
                        catch { }
                        try
                        {
                            if (errorTask != null) stderr = await errorTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                        }
                        catch { }

                        return ClassifyAndLogOutcome(-1, true, output, stderr);
                    }
                    finally
                    {
                        // Dispose() only drops our handle; never leave agy running behind us
                        try { if (!process.HasExited) process.Kill(true); } catch { }
                    }
                }

                return ClassifyAndLogOutcome(exitCode, false, output, stderr);
            }
            catch (OperationCanceledException)
            {
                return ClassifyAndLogOutcome(-1, true, string.Empty, string.Empty);
            }
            catch (Exception ex)
            {
                return ClassifyAndLogOutcome(-1, false, string.Empty, ex.GetType().Name + ": " + ex.Message);
            }
        }
    }

    public class CodexProvider : IUsageProvider, ICredentialWatch, IAccountReader
    {
        public string Id => "AIUsage_Codex";
        public string DisplayName => "Codex CLI";

        public string CustomPath { get; set; }

        private List<string> AuthPaths()
        {
            var paths = new List<string>();
            var custom = ProviderHelper.ResolveCustomFile(CustomPath, "auth.json");
            if (custom != null) paths.Add(custom);
            paths.Add(ProviderHelper.ResolvePath(@"%CODEX_HOME%\auth.json"));
            paths.Add(ProviderHelper.ResolvePath(@"%USERPROFILE%\.codex\auth.json"));
            if (!paths.Any(File.Exists))
            {
                // Codex signed in inside WSL (only checked while WSL is already running)
                string _wsl = WslHelper.FindFile(@".codex\auth.json");
                if (_wsl != null) paths.Add(_wsl);
            }
            return paths;
        }

        private (string token, string id) GetCreds()
        {
            foreach (var path in AuthPaths())
            {
                if (File.Exists(path))
                {
                    try
                    {
                        var json = File.ReadAllText(path);
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("tokens", out var t))
                        {
                            var token = UsageParsers.GetString(t, "access_token");
                            var id = UsageParsers.GetString(t, "account_id");
                            if (!string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(id))
                                return (token, id);
                        }
                    }
                    catch { }
                }
            }
            return (null, null);
        }

        public string ReadAccount()
        {
            foreach (var path in AuthPaths())
            {
                if (File.Exists(path))
                {
                    try
                    {
                        var json = File.ReadAllText(path);
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("tokens", out var t) && t.ValueKind == JsonValueKind.Object)
                        {
                            string idToken = UsageParsers.GetString(t, "id_token");
                            if (string.IsNullOrEmpty(idToken)) continue;
                            using var payload = ExtraHelper.JwtPayload(idToken);
                            if (payload != null)
                            {
                                string email = UsageParsers.GetString(payload.RootElement, "email")?.Trim();
                                if (!string.IsNullOrEmpty(email)) return email;
                            }
                        }
                    }
                    catch { }
                }
            }
            return null;
        }

        public string CredentialSignature()
        {
            foreach (var path in AuthPaths()) if (File.Exists(path)) return ProviderHelper.FileSignature(path);
            return "missing";
        }

        private bool CredsFileExists()
        {
            foreach (var path in AuthPaths()) if (File.Exists(path)) return true;
            return false;
        }

        public bool IsInstalled()
        {
            return CredsFileExists();
        }

        public UsageDetection Detect()
        {
            if (!IsInstalled()) return UsageDetection.NotInstalled;
            return GetCreds().token != null ? UsageDetection.Detected : UsageDetection.NotLoggedIn;
        }

        public async Task<UsageResult> FetchAsync(CancellationToken ct)
        {
            var creds = GetCreds();
            if (creds.token == null)
            {
                return IsInstalled() ? UsageResult.Fail(UsageStatus.NotLoggedIn) : UsageResult.Fail(UsageStatus.NotInstalled);
            }

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://chatgpt.com/backend-api/wham/usage");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", creds.token);
                req.Headers.TryAddWithoutValidation("ChatGPT-Account-ID", creds.id);
                req.Headers.TryAddWithoutValidation("OpenAI-Beta", "codex-1");
                req.Headers.TryAddWithoutValidation("originator", "codex_cli_rs");
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                using var res = await ProviderHelper.Client.SendAsync(req, ct);
                if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized || res.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    return UsageResult.Fail(UsageStatus.AuthExpired);
                }
                if (res.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                {
                    return UsageResult.Fail(UsageStatus.RateLimited, res.Headers.RetryAfter?.Delta);
                }
                res.EnsureSuccessStatusCode();

                var json = await res.Content.ReadAsStringAsync();
                List<UsageWindow> windows;
                string plan;
                UsageParsers.ParseCodex(json, DateTimeOffset.UtcNow, out windows, out plan);
                return UsageResult.Ok(windows, plan);
            }
            catch
            {
                return UsageResult.Fail(UsageStatus.Error);
            }
        }
    }

    public class CopilotProvider : IUsageProvider, ICredentialWatch, IAccountReader
    {
        public string Id => "AIUsage_Copilot";
        public string DisplayName => "GitHub Copilot";

        private static readonly TimeSpan GhTimeout = TimeSpan.FromSeconds(10);

        // result of the last background poll's token lookup.
        // Detect() runs on the Settings UI thread and must stay purely local (files and
        // PATH), so `gh auth token` is only ever started from FetchAsync.
        private volatile int _tokenState; // 0 = not tried yet, 1 = token found, 2 = none

        private volatile string _customPath;

        public string CustomPath
        {
            get { return _customPath; }
            set { _customPath = value; }
        }

        // hosts.json / apps.json the user pointed at (a file, or a folder holding them),
        // followed by the default github-copilot ones
        private List<string> ConfigFiles()
        {
            var files = new List<string>();
            var custom = ProviderHelper.ResolveCustomFile(CustomPath, "apps.json", "hosts.json");
            if (custom != null) files.Add(custom);
            files.Add(ProviderHelper.ResolvePath(@"%LOCALAPPDATA%\github-copilot\apps.json"));
            files.Add(ProviderHelper.ResolvePath(@"%LOCALAPPDATA%\github-copilot\hosts.json"));
            return files;
        }

        private bool HasConfigFile()
        {
            foreach (var path in ConfigFiles()) if (File.Exists(path)) return true;
            return false;
        }

        private string ReadFileToken()
        {
            foreach (var path in ConfigFiles())
            {
                if (File.Exists(path))
                {
                    try
                    {
                        var json = File.ReadAllText(path);
                        using var doc = JsonDocument.Parse(json);
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (prop.Value.ValueKind == JsonValueKind.Object && prop.Value.TryGetProperty("oauth_token", out var t))
                            {
                                var token = t.GetString();
                                if (!string.IsNullOrEmpty(token)) return token;
                            }
                        }
                    }
                    catch { }
                }
            }
            return null;
        }

        // `gh auth token`: local only, hidden, stdin/stderr closed, killed after GhTimeout
        private static string RunGhAuthToken()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "gh",
                    Arguments = "auth token",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                Process proc;
                try {
                    proc = Process.Start(psi);
                } catch { return null; }
                if (proc == null) return null;

                try { proc.StandardInput.Close(); } catch { }
                var errTask = proc.StandardError.ReadToEndAsync();
                var outTask = proc.StandardOutput.ReadToEndAsync();

                if (!proc.WaitForExit((int)GhTimeout.TotalMilliseconds))
                {
                    try { proc.Kill(true); } catch { }
                    return null;
                }

                if (!outTask.Wait(2000)) return null;
                var output = outTask.Result;
                if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
                    return output.Trim();
            }
            catch { }
            return null;
        }

        // never blocks longer than GhTimeout (+ a moment to drain the pipe)
        private static readonly string[] TokenEnv = { "COPILOT_GITHUB_TOKEN", "GH_TOKEN", "GITHUB_TOKEN" };

        // Copilot CLI ("copilot" login) keeps its GitHub token in Windows Credential Manager
        private static string ReadCopilotCliToken()
        {
            foreach (string _filter in new[] { "https://github.com:*.copilot-cli", "copilot-cli/https://github.com:*" })
            {
                foreach (var _e in ProviderHelper.CredentialManagerEntries(_filter))
                {
                    if (!string.IsNullOrEmpty(_e.Secret) && _e.Secret.IndexOf('\n') < 0) return _e.Secret;
                }
            }
            return null;
        }

        private readonly object _loginCacheLock = new object();
        private string _cachedLoginSig;
        private string _cachedLogin;
        private bool _hasCachedLogin;

        private static string HostsYmlPath()
        {
            return ProviderHelper.ResolvePath(@"%APPDATA%\GitHub CLI\hosts.yml");
        }

        public static string ReadHostsYmlUser()
        {
            try
            {
                string path = HostsYmlPath();
                if (!File.Exists(path)) return null;

                bool inGithub = false;
                foreach (string rawLine in File.ReadLines(path))
                {
                    if (string.IsNullOrWhiteSpace(rawLine)) continue;
                    string trimmedStart = rawLine.TrimStart(' ', '\t');
                    if (trimmedStart.StartsWith("#", StringComparison.Ordinal)) continue;

                    int indent = rawLine.Length - trimmedStart.Length;
                    if (indent == 0)
                    {
                        string key = trimmedStart.TrimEnd();
                        inGithub = key.StartsWith("github.com:", StringComparison.OrdinalIgnoreCase)
                            || key.StartsWith("\"github.com\":", StringComparison.OrdinalIgnoreCase)
                            || key.StartsWith("'github.com':", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }

                    if (inGithub && trimmedStart.StartsWith("user:", StringComparison.Ordinal))
                    {
                        string val = trimmedStart.Substring(5);
                        int hash = val.IndexOf('#');
                        if (hash >= 0) val = val.Substring(0, hash);
                        val = val.Trim().Trim('"', '\'').Trim();
                        if (!string.IsNullOrEmpty(val)) return val;
                    }
                }
            }
            catch { }
            return null;
        }

        public string ReadAccount()
        {
            try
            {
                string sig = CredentialSignature();
                lock (_loginCacheLock)
                {
                    if (_hasCachedLogin && string.Equals(_cachedLoginSig, sig, StringComparison.Ordinal))
                    {
                        return _cachedLogin;
                    }
                }
                return ReadHostsYmlUser();
            }
            catch
            {
                return null;
            }
        }

        private async Task<string> GetOrFetchLoginAsync(string token, string sig, CancellationToken ct)
        {
            lock (_loginCacheLock)
            {
                if (_hasCachedLogin && string.Equals(_cachedLoginSig, sig, StringComparison.Ordinal))
                {
                    return _cachedLogin;
                }
            }

            string login = null;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/user");
                req.Headers.Authorization = new AuthenticationHeaderValue("token", token);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Headers.TryAddWithoutValidation("Editor-Version", "vscode/1.96.2");
                req.Headers.TryAddWithoutValidation("Editor-Plugin-Version", "copilot-chat/0.26.7");
                req.Headers.TryAddWithoutValidation("User-Agent", "GitHubCopilotChat/0.26.7");
                req.Headers.TryAddWithoutValidation("X-Github-Api-Version", "2025-04-01");

                using var res = await ProviderHelper.Client.SendAsync(req, ct).ConfigureAwait(false);
                if (res.IsSuccessStatusCode)
                {
                    string json = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    login = UsageParsers.GetString(doc.RootElement, "login")?.Trim();
                    if (string.IsNullOrEmpty(login)) login = null;
                }
            }
            catch { }

            if (string.IsNullOrEmpty(login))
            {
                login = ReadHostsYmlUser();
            }

            lock (_loginCacheLock)
            {
                _cachedLoginSig = sig;
                _cachedLogin = login;
                _hasCachedLogin = true;
            }

            return login;
        }

        public string CredentialSignature()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var _e in ProviderHelper.CredentialManagerEntries("https://github.com:*.copilot-cli")) sb.Append(_e.Target).Append(_e.Written).Append(';');
            foreach (var _e in ProviderHelper.CredentialManagerEntries("gh:github.com*")) sb.Append(_e.Target).Append(_e.Written).Append(';');
            foreach (var _f in ConfigFiles()) sb.Append(ProviderHelper.FileSignature(_f)).Append(';');
            sb.Append(ProviderHelper.FileSignature(HostsYmlPath())).Append(';');
            foreach (string _name in TokenEnv)
            {
                string _env = Environment.GetEnvironmentVariable(_name);
                if (!string.IsNullOrWhiteSpace(_env))
                {
                    byte[] _bytes = Encoding.UTF8.GetBytes(_env.Trim());
                    sb.Append(_name).Append('=').Append(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(_bytes), 0, 8)).Append(';');
                    Array.Clear(_bytes, 0, _bytes.Length);
                    break;
                }
            }
            return sb.ToString();
        }

        private string ReadToken()
        {
            foreach (string _name in TokenEnv)
            {
                string _env = Environment.GetEnvironmentVariable(_name);
                if (!string.IsNullOrWhiteSpace(_env)) return _env.Trim();
            }
            var token = ReadFileToken();
            if (!string.IsNullOrEmpty(token)) return token;
            token = ReadCopilotCliToken();
            if (!string.IsNullOrEmpty(token)) return token;
            if (ProviderHelper.IsOnPath("gh")) return RunGhAuthToken();
            return null;
        }

        public bool IsInstalled()
        {
            return ProviderHelper.IsOnPath("gh") || ProviderHelper.IsOnPath("copilot") || HasConfigFile()
                || ProviderHelper.CredentialManagerEntries("https://github.com:*.copilot-cli").Count > 0;
        }

        public UsageDetection Detect()
        {
            try
            {
                if (!IsInstalled()) return UsageDetection.NotInstalled;

                if (!string.IsNullOrEmpty(ReadFileToken())) return UsageDetection.Detected;

                // only `gh` is left: whether it is signed in is learned by the first poll
                return _tokenState == 2 ? UsageDetection.NotLoggedIn : UsageDetection.Detected;
            }
            catch
            {
                return UsageDetection.NotLoggedIn;
            }
        }

        public async Task<UsageResult> FetchAsync(CancellationToken ct)
        {
            if (!IsInstalled()) return UsageResult.Fail(UsageStatus.NotInstalled);

            // FetchAsync already runs on a pool thread (UsageRegistry.PollAsync)
            var token = await Task.Run(() => ReadToken(), ct);
            _tokenState = string.IsNullOrEmpty(token) ? 2 : 1;
            if (string.IsNullOrEmpty(token)) return UsageResult.Fail(UsageStatus.NotLoggedIn);

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/copilot_internal/user");
                req.Headers.Authorization = new AuthenticationHeaderValue("token", token);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Headers.TryAddWithoutValidation("Editor-Version", "vscode/1.96.2");
                req.Headers.TryAddWithoutValidation("Editor-Plugin-Version", "copilot-chat/0.26.7");
                req.Headers.TryAddWithoutValidation("User-Agent", "GitHubCopilotChat/0.26.7");
                req.Headers.TryAddWithoutValidation("X-Github-Api-Version", "2025-04-01");

                using var res = await ProviderHelper.Client.SendAsync(req, ct);
                if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized || res.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    return UsageResult.Fail(UsageStatus.AuthExpired);
                }
                if (res.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    string _noPlanLogin = await GetOrFetchLoginAsync(token, CredentialSignature(), ct).ConfigureAwait(false);
                    return UsageResult.Fail(UsageStatus.NoPlan, null, _noPlanLogin);
                }
                if (res.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                {
                    return UsageResult.Fail(UsageStatus.RateLimited, res.Headers.RetryAfter?.Delta);
                }
                res.EnsureSuccessStatusCode();

                var json = await res.Content.ReadAsStringAsync();
                var windows = UsageParsers.ParseCopilot(json);
                var login = await GetOrFetchLoginAsync(token, CredentialSignature(), ct).ConfigureAwait(false);

                // signed in, but the account has no Copilot plan that reports a quota
                if (windows.Count == 0) return UsageResult.Fail(UsageStatus.NoPlan, null, login);

                return UsageResult.Ok(windows, null, login);
            }
            catch
            {
                return UsageResult.Fail(UsageStatus.Error);
            }
        }
    }
    public class GeminiProvider : IUsageProvider, ICredentialWatch, IAccountReader
    {
        public string Id => "AIUsage_Gemini";
        public string DisplayName => "Gemini CLI";

        public string CustomPath { get; set; }

        private string AccountsPath()
        {
            var custom = ProviderHelper.ResolveCustomFile(CustomPath, "google_accounts.json");
            if (custom != null) return custom;
            return ProviderHelper.ResolvePath(@"%USERPROFILE%\.gemini\google_accounts.json");
        }

        public string ReadAccount()
        {
            try
            {
                string path = AccountsPath();
                if (!File.Exists(path)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                string active = UsageParsers.GetString(doc.RootElement, "active")?.Trim();
                return string.IsNullOrEmpty(active) ? null : active;
            }
            catch
            {
                return null;
            }
        }

        public string CredentialSignature()
        {
            string _path = ProviderHelper.ResolveCustomFile(CustomPath, "oauth_creds.json") ?? ProviderHelper.ResolvePath(@"%USERPROFILE%\.gemini\oauth_creds.json");
            return ProviderHelper.FileSignature(_path) + ";" + ProviderHelper.FileSignature(AccountsPath());
        }

        public bool IsInstalled()
        {
            var credsExist = ProviderHelper.ResolveCustomFile(CustomPath, "oauth_creds.json") != null
                || File.Exists(ProviderHelper.ResolvePath(@"%USERPROFILE%\.gemini\oauth_creds.json"));
            return credsExist && ProviderHelper.IsOnPath("gemini");
        }

        public UsageDetection Detect()
        {
            return IsInstalled() ? UsageDetection.Detected : UsageDetection.NotInstalled;
        }

        public async Task<UsageResult> FetchAsync(CancellationToken ct)
        {
            string _path = ProviderHelper.ResolveCustomFile(CustomPath, "oauth_creds.json") ?? ProviderHelper.ResolvePath(@"%USERPROFILE%\.gemini\oauth_creds.json");
            if (!File.Exists(_path)) return UsageResult.Fail(UsageStatus.NotInstalled);
            try
            {
                var _result = await GeminiQuota.FetchAsync(_path, ct).ConfigureAwait(false);
                if (_result.Status == UsageStatus.Ok) _result.Account = ReadAccount();
                return _result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return UsageResult.Fail(UsageStatus.Error);
            }
        }
    }

    public interface ILoginLauncher
    {
        ProcessStartInfo BuildProcessStartInfo(string providerId);
        Process Launch(string providerId);
    }

    public class DefaultLoginLauncher : ILoginLauncher
    {
        public static Func<string, ProcessStartInfo> CustomBuilder { get; set; }
        public static Func<ProcessStartInfo, Process> ProcessStarter { get; set; } = psi => Process.Start(psi);

        public static bool IsValidExecutable(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                string resolved = ProviderHelper.ResolvePath(path.Trim().Trim('"'));
                if (!File.Exists(resolved)) return false;

                // the path ends up inside a `cmd /k` / Windows Terminal command line of an
                // elevated process: refuse anything cmd or wt would interpret as syntax
                if (resolved.IndexOfAny(new[] { '&', '|', '<', '>', '^', '%', '"', ';', '!', '`', '\r', '\n' }) >= 0) return false;

                string ext = Path.GetExtension(resolved);
                return string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static string ResolveExe(string customPath, string defaultExe, params string[] fileNames)
        {
            if (!string.IsNullOrWhiteSpace(customPath))
            {
                if (IsValidExecutable(customPath))
                {
                    return ProviderHelper.ResolvePath(customPath.Trim().Trim('"'));
                }
                var customFile = ProviderHelper.ResolveCustomFile(customPath, fileNames);
                if (IsValidExecutable(customFile)) return customFile;
            }

            if (ProviderHelper.IsOnPath(defaultExe)) return defaultExe;
            if (ProviderHelper.IsOnPath(defaultExe + ".cmd")) return defaultExe + ".cmd";
            if (ProviderHelper.IsOnPath(defaultExe + ".exe")) return defaultExe + ".exe";
            return defaultExe;
        }

        public ProcessStartInfo BuildProcessStartInfo(string providerId)
        {
            if (CustomBuilder != null)
            {
                var custom = CustomBuilder(providerId);
                if (custom != null) return custom;
            }

            var provider = UsageRegistry.Find(providerId);
            if (provider == null) return null;

            string exe = null;
            string cliArgs = null;
            string title = null;
            string banner = null;
            var env = new Dictionary<string, string>();

            switch (providerId)
            {
                case "AIUsage_Claude":
                    {
                        var claude = provider as ClaudeProvider;
                        string cand = claude != null ? claude.GetExePath() : null;
                        if (IsValidExecutable(cand))
                        {
                            exe = cand;
                        }
                        else
                        {
                            exe = ResolveExe(provider.CustomPath, "claude", "claude.cmd", "claude.exe");
                        }
                        cliArgs = "auth login";
                        title = "SideMon - Claude sign-in";

                        var claudeConfigDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
                        if (!string.IsNullOrWhiteSpace(claudeConfigDir))
                        {
                            env["CLAUDE_CONFIG_DIR"] = claudeConfigDir;
                        }
                    }
                    break;

                case "AIUsage_Agy":
                    {
                        if (IsValidExecutable(provider.CustomPath))
                        {
                            exe = ProviderHelper.ResolvePath(provider.CustomPath.Trim().Trim('"'));
                        }
                        else
                        {
                            var customAgy = ProviderHelper.ResolveCustomFile(provider.CustomPath, "agy.exe", "agy.cmd");
                            if (IsValidExecutable(customAgy))
                            {
                                exe = customAgy;
                            }
                            else
                            {
                                string localAgy = ProviderHelper.ResolvePath(@"%LOCALAPPDATA%\agy\bin\agy.exe");
                                if (File.Exists(localAgy)) exe = localAgy;
                                else exe = ResolveExe(null, "agy", "agy.exe", "agy.cmd");
                            }
                        }
                        cliArgs = string.Empty;
                        title = "SideMon - agy sign-in";
                    }
                    break;

                case "AIUsage_Gemini":
                    {
                        if (IsValidExecutable(provider.CustomPath))
                        {
                            exe = ProviderHelper.ResolvePath(provider.CustomPath.Trim().Trim('"'));
                        }
                        else
                        {
                            var customGemini = ProviderHelper.ResolveCustomFile(provider.CustomPath, "gemini.exe", "gemini.cmd");
                            if (IsValidExecutable(customGemini))
                            {
                                exe = customGemini;
                            }
                            else
                            {
                                exe = ResolveExe(null, "gemini", "gemini.exe", "gemini.cmd");
                            }
                        }
                        cliArgs = string.Empty;
                        title = "SideMon - Gemini sign-in";
                        banner = "Please choose 'Login with Google' in Gemini CLI";
                    }
                    break;

                case "AIUsage_Codex":
                    {
                        if (IsValidExecutable(provider.CustomPath))
                        {
                            exe = ProviderHelper.ResolvePath(provider.CustomPath.Trim().Trim('"'));
                        }
                        else
                        {
                            exe = ResolveExe(null, "codex", "codex.exe", "codex.cmd");
                        }
                        cliArgs = "login";
                        title = "SideMon - Codex sign-in";
                    }
                    break;

                case "AIUsage_Copilot":
                    {
                        if (IsValidExecutable(provider.CustomPath))
                        {
                            exe = ProviderHelper.ResolvePath(provider.CustomPath.Trim().Trim('"'));
                        }
                        else
                        {
                            exe = ResolveExe(null, "gh", "gh.exe", "gh.cmd");
                        }
                        cliArgs = "auth login";
                        title = "SideMon - GitHub Copilot sign-in";
                    }
                    break;

                case "AIUsage_Grok":
                    {
                        if (IsValidExecutable(provider.CustomPath))
                        {
                            exe = ProviderHelper.ResolvePath(provider.CustomPath.Trim().Trim('"'));
                        }
                        else
                        {
                            exe = ResolveExe(null, "grok", "grok.exe", "grok.cmd");
                        }
                        cliArgs = "login";
                        title = "SideMon - Grok sign-in";
                    }
                    break;

                default:
                    return null;
            }

            if (string.IsNullOrWhiteSpace(exe)) return null;

            string target = exe.Contains(" ") ? $"\"{exe}\"" : exe;
            string cliFull = string.IsNullOrWhiteSpace(cliArgs) ? target : $"{target} {cliArgs}";
            string cmdBody = string.IsNullOrEmpty(banner) ? cliFull : $"echo {banner} & echo. & {cliFull}";

            string wtPath = FindWindowsTerminal();
            var psi = new ProcessStartInfo();
            psi.UseShellExecute = false;

            foreach (var kvp in env)
            {
                psi.Environment[kvp.Key] = kvp.Value;
            }

            if (!string.IsNullOrEmpty(wtPath))
            {
                psi.FileName = wtPath;
                psi.Arguments = $"--title \"{title}\" cmd.exe /k \"{cmdBody}\"";
            }
            else
            {
                psi.FileName = "cmd.exe";
                psi.Arguments = $"/k \"title {title} & {cmdBody}\"";
            }

            return psi;
        }

        public Process Launch(string providerId)
        {
            var psi = BuildProcessStartInfo(providerId);
            if (psi == null) return null;
            try
            {
                return ProcessStarter != null ? ProcessStarter(psi) : Process.Start(psi);
            }
            catch
            {
                return null;
            }
        }

        private static string FindWindowsTerminal()
        {
            if (ProviderHelper.IsOnPath("wt")) return "wt.exe";
            string wtApp = ProviderHelper.ResolvePath(@"%LOCALAPPDATA%\Microsoft\WindowsApps\wt.exe");
            if (File.Exists(wtApp)) return wtApp;
            return null;
        }
    }
}
