using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

// API-key coding plans (z.ai, Kimi Code, MiniMax, OpenRouter), WSL sign-in discovery and the
// Gemini CLI quota API. Request shapes follow the public docs of steipete/CodexBar (MIT) and
// the providers' own documentation. Keys/tokens are read locally, sent only to the provider's
// own HTTPS endpoint, never logged, stored or shown.
namespace SidebarDiagnostics.Monitoring.Providers
{
    // API key from (1) the provider's "Custom path" field in Settings > Monitors > AI Usage:
    // either a path to a text file holding the key or the key itself, or (2) environment vars.
    internal static class KeyHelper
    {
        public static string ResolveKey(string custom, params string[] envNames)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(custom))
                {
                    string _c = custom.Trim().Trim('"');
                    string _path = ProviderHelper.ResolvePath(_c);
                    if (File.Exists(_path))
                    {
                        string _k = File.ReadAllText(_path).Trim();
                        if (_k.Length > 0 && !ExtraHelper.HasNewline(_k)) return _k;
                    }
                    else if (_c.IndexOfAny(new[] { '\\', '/', ' ' }) < 0 && _c.Length >= 16)
                    {
                        return _c;
                    }
                }
            }
            catch { }

            foreach (string _name in envNames)
            {
                string _v = ExtraHelper.Env(_name);
                if (_v == null)
                {
                    try { _v = Environment.GetEnvironmentVariable(_name, EnvironmentVariableTarget.User); } catch { }
                }
                if (!string.IsNullOrWhiteSpace(_v)) return _v.Trim();
            }
            return null;
        }

        public static string Signature(string key)
        {
            return key == null ? "missing" : "present|" + ExtraHelperHash(key);
        }

        private static string ExtraHelperHash(string s)
        {
            unchecked
            {
                int h = 17;
                foreach (char c in s) h = h * 31 + c;
                return h.ToString("x8", CultureInfo.InvariantCulture);
            }
        }

        public static async Task<(HttpResponseMessage res, string body)> GetAsync(string url, string bearer, CancellationToken ct)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            var res = await ProviderHelper.Client.SendAsync(req, ct).ConfigureAwait(false);
            string body = res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync().ConfigureAwait(false) : null;
            return (res, body);
        }

        public static DateTimeOffset? FromEpoch(double v)
        {
            if (v <= 0) return null;
            return v > 100_000_000_000d ? DateTimeOffset.FromUnixTimeMilliseconds((long)v) : DateTimeOffset.FromUnixTimeSeconds((long)v);
        }

        // classify a window by how far away its reset is
        public static UsageKind KindFromReset(DateTimeOffset? reset)
        {
            if (reset == null) return UsageKind.Monthly;
            TimeSpan left = reset.Value - DateTimeOffset.Now;
            if (left <= TimeSpan.FromHours(5.1)) return UsageKind.FiveHour;
            if (left <= TimeSpan.FromDays(7.1)) return UsageKind.Weekly;
            return UsageKind.Monthly;
        }

        public static double Num(JsonElement obj, string name, double fallback = double.NaN)
        {
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v)) return fallback;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d)) return d;
            if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            return fallback;
        }
    }

    // Reads Claude Code / Codex sign-ins that live inside WSL. Only looks while a WSL VM is
    // already running (never starts one), and caches the lookup for 10 minutes.
    internal static class WslHelper
    {
        private static readonly object _lock = new object();
        private static readonly Dictionary<string, (DateTime at, string path)> _cache = new Dictionary<string, (DateTime, string)>();

        public static string FindFile(string relative)
        {
            lock (_lock)
            {
                if (_cache.TryGetValue(relative, out var hit) && DateTime.UtcNow - hit.at < TimeSpan.FromMinutes(10))
                {
                    return hit.path != null && File.Exists(hit.path) ? hit.path : null;
                }
            }

            string found = null;
            try
            {
                if (IsWslRunning())
                {
                    foreach (string distro in Distros())
                    {
                        foreach (string root in new[] { @"\\wsl.localhost\" + distro, @"\\wsl$\" + distro })
                        {
                            string home = Path.Combine(root, "home");
                            if (!Directory.Exists(home)) continue;
                            foreach (string user in Directory.EnumerateDirectories(home))
                            {
                                string f = Path.Combine(user, relative);
                                if (File.Exists(f)) { found = f; break; }
                            }
                            if (found != null) break;
                            string rootFile = Path.Combine(root, "root", relative);
                            if (File.Exists(rootFile)) { found = rootFile; break; }
                        }
                        if (found != null) break;
                    }
                }
            }
            catch { }

            lock (_lock) { _cache[relative] = (DateTime.UtcNow, found); }
            return found;
        }

        private static bool IsWslRunning()
        {
            try
            {
                foreach (string name in new[] { "vmmemWSL", "vmmem" })
                {
                    Process[] p = Process.GetProcessesByName(name);
                    bool any = p.Length > 0;
                    foreach (var x in p) x.Dispose();
                    if (any) return true;
                }
            }
            catch { }
            return false;
        }

        private static IEnumerable<string> Distros()
        {
            var list = new List<string>();
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
                if (key == null) return list;
                foreach (string sub in key.GetSubKeyNames())
                {
                    using var d = key.OpenSubKey(sub);
                    string name = d?.GetValue("DistributionName") as string;
                    if (!string.IsNullOrWhiteSpace(name) && name.IndexOf("docker", StringComparison.OrdinalIgnoreCase) < 0) list.Add(name);
                }
            }
            catch { }
            return list;
        }
    }

    public abstract class ApiKeyProviderBase : IUsageProvider, ICredentialWatch
    {
        public abstract string Id { get; }
        public abstract string DisplayName { get; }
        public string CustomPath { get; set; }
        protected abstract string[] EnvNames { get; }

        protected string Key() => KeyHelper.ResolveKey(CustomPath, EnvNames);

        public bool IsInstalled() => Key() != null;

        public UsageDetection Detect() => IsInstalled() ? UsageDetection.Detected : UsageDetection.NotInstalled;

        public string CredentialSignature() => KeyHelper.Signature(Key());

        public async Task<UsageResult> FetchAsync(CancellationToken ct)
        {
            string key = Key();
            if (key == null) return UsageResult.Fail(UsageStatus.NotInstalled);
            try
            {
                return await FetchWithKeyAsync(key, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return UsageResult.Fail(UsageStatus.Error);
            }
            catch
            {
                return UsageResult.Fail(UsageStatus.Error);
            }
        }

        protected abstract Task<UsageResult> FetchWithKeyAsync(string key, CancellationToken ct);
    }

    // z.ai GLM Coding Plan: GET /api/monitor/usage/quota/limit (Global or BigModel CN host).
    public class ZaiProvider : ApiKeyProviderBase
    {
        public override string Id => "AIUsage_Zai";
        public override string DisplayName => "z.ai";
        protected override string[] EnvNames => new[] { "Z_AI_API_KEY", "ZAI_API_KEY" };

        protected override async Task<UsageResult> FetchWithKeyAsync(string key, CancellationToken ct)
        {
            string host = ExtraHelper.Env("Z_AI_API_HOST");
            string url = ExtraHelper.Env("Z_AI_QUOTA_URL");
            if (url == null || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                host = string.IsNullOrWhiteSpace(host) ? "api.z.ai" : host.Replace("https://", "").Trim('/');
                url = "https://" + host + "/api/monitor/usage/quota/limit";
            }

            var (res, body) = await KeyHelper.GetAsync(url, key, ct).ConfigureAwait(false);
            using (res)
            {
                var fail = ExtraHelper.FromStatus(res);
                if (fail != null) return fail;
                if (body == null) return UsageResult.Fail(UsageStatus.Error);
                var windows = Parse(body, out string plan);
                return windows.Count == 0 ? UsageResult.Fail(UsageStatus.NoPlan) : UsageResult.Ok(windows, plan);
            }
        }

        public static List<UsageWindow> Parse(string json, out string plan)
        {
            plan = null;
            var list = new List<UsageWindow>();
            using var doc = JsonDocument.Parse(json);
            JsonElement data = doc.RootElement;
            if (data.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object) data = d;
            foreach (string p in new[] { "planName", "plan", "plan_type", "packageName", "level" })
            {
                string s = UsageParsers.GetString(data, p);
                if (!string.IsNullOrWhiteSpace(s)) { plan = s.Trim(); break; }
            }
            if (!data.TryGetProperty("limits", out var limits) || limits.ValueKind != JsonValueKind.Array) return list;

            foreach (var lim in limits.EnumerateArray())
            {
                string type = UsageParsers.GetString(lim, "type") ?? string.Empty;
                bool mcp = type.Equals("TIME_LIMIT", StringComparison.OrdinalIgnoreCase);
                if (!mcp && !type.Equals("TOKENS_LIMIT", StringComparison.OrdinalIgnoreCase) && !type.Equals("CREDIT_LIMIT", StringComparison.OrdinalIgnoreCase)) continue;

                double pct = KeyHelper.Num(lim, "percentage");
                double total = KeyHelper.Num(lim, "usage");
                double current = KeyHelper.Num(lim, "currentValue");
                double remaining = KeyHelper.Num(lim, "remaining");
                if (total > 0 && !double.IsNaN(current)) pct = current / total * 100d;
                else if (total > 0 && !double.IsNaN(remaining)) pct = (total - remaining) / total * 100d;
                if (double.IsNaN(pct)) continue;

                DateTimeOffset? reset = KeyHelper.FromEpoch(KeyHelper.Num(lim, "nextResetTime", 0));
                UsageKind kind = KeyHelper.KindFromReset(reset);
                list.Add(new UsageWindow
                {
                    Kind = mcp ? UsageKind.Monthly : kind,
                    Slot = mcp ? "name:MCP" : null,
                    UsedPercent = Math.Max(0, Math.Min(100, pct)),
                    ResetsAt = reset
                });
            }
            return list;
        }
    }

    // Kimi Code: GET https://api.kimi.com/coding/v1/usages (count-based windows).
    public class KimiProvider : ApiKeyProviderBase
    {
        public override string Id => "AIUsage_Kimi";
        public override string DisplayName => "Kimi Code";
        protected override string[] EnvNames => new[] { "KIMI_CODE_API_KEY" };

        protected override async Task<UsageResult> FetchWithKeyAsync(string key, CancellationToken ct)
        {
            var (res, body) = await KeyHelper.GetAsync("https://api.kimi.com/coding/v1/usages", key, ct).ConfigureAwait(false);
            using (res)
            {
                var fail = ExtraHelper.FromStatus(res);
                if (fail != null) return fail;
                if (body == null) return UsageResult.Fail(UsageStatus.Error);
                var windows = Parse(body);
                return windows.Count == 0 ? UsageResult.Fail(UsageStatus.NoPlan) : UsageResult.Ok(windows);
            }
        }

        private static UsageWindow FromDetail(JsonElement detail, UsageKind? forced)
        {
            double limit = KeyHelper.Num(detail, "limit");
            double used = KeyHelper.Num(detail, "used");
            double remaining = KeyHelper.Num(detail, "remaining");
            double ratio = KeyHelper.Num(detail, "ratio");
            double pct = double.NaN;
            if (limit > 0 && !double.IsNaN(used)) pct = used / limit * 100d;
            else if (limit > 0 && !double.IsNaN(remaining)) pct = (limit - remaining) / limit * 100d;
            else if (!double.IsNaN(ratio)) pct = ratio <= 1 ? ratio * 100d : ratio;
            if (double.IsNaN(pct)) return null;
            DateTimeOffset? reset = UsageParsers.ParseDate(UsageParsers.GetString(detail, "resetTime") ?? UsageParsers.GetString(detail, "reset_time"));
            return new UsageWindow { Kind = forced ?? KeyHelper.KindFromReset(reset), UsedPercent = Math.Max(0, Math.Min(100, pct)), ResetsAt = reset };
        }

        public static List<UsageWindow> Parse(string json)
        {
            var list = new List<UsageWindow>();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Array)
            {
                foreach (var l in limits.EnumerateArray())
                {
                    UsageKind? kind = null;
                    if (l.TryGetProperty("window", out var w) && w.ValueKind == JsonValueKind.Object)
                    {
                        double dur = KeyHelper.Num(w, "duration");
                        string unit = UsageParsers.GetString(w, "timeUnit") ?? string.Empty;
                        double minutes = unit.Contains("HOUR") ? dur * 60 : unit.Contains("DAY") ? dur * 1440 : dur;
                        if (minutes > 0) kind = minutes <= 300 ? UsageKind.FiveHour : minutes <= 10080 ? UsageKind.Weekly : UsageKind.Monthly;
                    }
                    if (l.TryGetProperty("detail", out var det))
                    {
                        var win = FromDetail(det, kind);
                        if (win != null && !list.Any(x => x.Kind == win.Kind && x.Slot == null)) list.Add(win);
                    }
                }
            }
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                var win = FromDetail(usage, null);
                if (win != null && !list.Any(x => x.Kind == win.Kind && x.Slot == null)) list.Add(win);
            }
            return list;
        }
    }

    // MiniMax Coding/Token Plan: GET /v1/api/openplatform/coding_plan/remains (Global, then CN).
    public class MiniMaxProvider : ApiKeyProviderBase
    {
        public override string Id => "AIUsage_MiniMax";
        public override string DisplayName => "MiniMax";
        protected override string[] EnvNames => new[] { "MINIMAX_CODING_API_KEY", "MINIMAX_API_KEY" };

        protected override async Task<UsageResult> FetchWithKeyAsync(string key, CancellationToken ct)
        {
            string custom = ExtraHelper.Env("MINIMAX_REMAINS_URL");
            var urls = new List<string>();
            if (custom != null && custom.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) urls.Add(custom);
            urls.Add("https://api.minimax.io/v1/api/openplatform/coding_plan/remains");
            urls.Add("https://api.minimaxi.com/v1/api/openplatform/coding_plan/remains");

            UsageResult last = UsageResult.Fail(UsageStatus.Error);
            foreach (string url in urls)
            {
                var (res, body) = await KeyHelper.GetAsync(url, key, ct).ConfigureAwait(false);
                using (res)
                {
                    var fail = ExtraHelper.FromStatus(res);
                    if (fail != null) { last = fail; continue; }
                    if (body == null) continue;
                    var windows = Parse(body, out string plan, out bool authError);
                    if (authError) { last = UsageResult.Fail(UsageStatus.AuthExpired); continue; }
                    if (windows.Count > 0) return UsageResult.Ok(windows, plan);
                    last = UsageResult.Fail(UsageStatus.NoPlan);
                }
            }
            return last;
        }

        public static List<UsageWindow> Parse(string json, out string plan, out bool authError)
        {
            plan = null;
            authError = false;
            var list = new List<UsageWindow>();
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("base_resp", out var br) && KeyHelper.Num(br, "status_code", 0) != 0)
            {
                authError = KeyHelper.Num(br, "status_code", 0) == 1004;
                return list;
            }
            JsonElement src = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : root;
            plan = UsageParsers.GetString(src, "current_subscribe_title") ?? UsageParsers.GetString(src, "plan_name");
            if (!src.TryGetProperty("model_remains", out var rows) || rows.ValueKind != JsonValueKind.Array) return list;

            foreach (var m in rows.EnumerateArray())
            {
                // percent fields (newer API), else counts; *_usage_count is the REMAINING count
                AddWindow(list, m, "current_interval", "start_time", "end_time", UsageKind.FiveHour);
                AddWindow(list, m, "current_weekly", "weekly_start_time", "weekly_end_time", UsageKind.Weekly);
                if (list.Count > 0) break;
            }
            return list;
        }

        private static void AddWindow(List<UsageWindow> list, JsonElement m, string prefix, string startKey, string endKey, UsageKind kind)
        {
            double pct = double.NaN;
            double remPct = KeyHelper.Num(m, prefix + "_remaining_percent");
            if (!double.IsNaN(remPct)) pct = 100d - remPct;
            else
            {
                double total = KeyHelper.Num(m, prefix + "_total_count");
                double used = KeyHelper.Num(m, prefix + "_used_count");
                double remaining = KeyHelper.Num(m, prefix + "_remaining_count");
                if (double.IsNaN(remaining)) remaining = KeyHelper.Num(m, prefix + "_usage_count");
                if (total > 0 && !double.IsNaN(used)) pct = used / total * 100d;
                else if (total > 0 && !double.IsNaN(remaining)) pct = (total - remaining) / total * 100d;
            }
            if (double.IsNaN(pct)) return;
            DateTimeOffset? reset = KeyHelper.FromEpoch(KeyHelper.Num(m, endKey, 0));
            if (reset == null && kind == UsageKind.FiveHour)
            {
                double remainsMs = KeyHelper.Num(m, "remains_time", 0);
                if (remainsMs > 0) reset = DateTimeOffset.Now.AddMilliseconds(remainsMs);
            }
            list.Add(new UsageWindow { Kind = kind, UsedPercent = Math.Max(0, Math.Min(100, pct)), ResetsAt = reset });
        }
    }

    // OpenRouter: key spending limit (GET /api/v1/key) and credit balance (GET /api/v1/credits).
    public class OpenRouterProvider : ApiKeyProviderBase
    {
        public override string Id => "AIUsage_OpenRouter";
        public override string DisplayName => "OpenRouter";
        protected override string[] EnvNames => new[] { "OPENROUTER_API_KEY" };

        protected override async Task<UsageResult> FetchWithKeyAsync(string key, CancellationToken ct)
        {
            const string api = "https://openrouter.ai/api/v1";
            var list = new List<UsageWindow>();

            var (kres, kbody) = await KeyHelper.GetAsync(api + "/key", key, ct).ConfigureAwait(false);
            using (kres)
            {
                var fail = ExtraHelper.FromStatus(kres);
                if (fail != null) return fail;
                if (kbody != null) list.AddRange(ParseKey(kbody));
            }

            try
            {
                var (cres, cbody) = await KeyHelper.GetAsync(api + "/credits", key, ct).ConfigureAwait(false);
                using (cres)
                {
                    if (cbody != null)
                    {
                        var w = ParseCredits(cbody);
                        if (w != null) list.Add(w);
                    }
                }
            }
            catch { }

            return list.Count == 0 ? UsageResult.Fail(UsageStatus.NoPlan) : UsageResult.Ok(list);
        }

        public static List<UsageWindow> ParseKey(string json)
        {
            var list = new List<UsageWindow>();
            using var doc = JsonDocument.Parse(json);
            JsonElement d = doc.RootElement.TryGetProperty("data", out var x) ? x : doc.RootElement;
            double limit = KeyHelper.Num(d, "limit");
            if (double.IsNaN(limit) || limit <= 0) return list; // no spending cap: nothing to show as a bar
            double remaining = KeyHelper.Num(d, "limit_remaining");
            string resetWindow = UsageParsers.GetString(d, "limit_reset") ?? string.Empty;
            double usedInWindow = resetWindow == "daily" ? KeyHelper.Num(d, "usage_daily") : resetWindow == "weekly" ? KeyHelper.Num(d, "usage_weekly") : resetWindow == "monthly" ? KeyHelper.Num(d, "usage_monthly") : KeyHelper.Num(d, "usage");
            double pct = !double.IsNaN(remaining) ? (limit - remaining) / limit * 100d : usedInWindow / limit * 100d;
            if (double.IsNaN(pct)) return list;
            list.Add(new UsageWindow
            {
                Kind = resetWindow == "weekly" ? UsageKind.Weekly : UsageKind.Monthly,
                Slot = "api",
                UsedPercent = Math.Max(0, Math.Min(100, pct)),
                Note = null
            });
            return list;
        }

        public static UsageWindow ParseCredits(string json)
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement d = doc.RootElement.TryGetProperty("data", out var x) ? x : doc.RootElement;
            double total = KeyHelper.Num(d, "total_credits");
            double used = KeyHelper.Num(d, "total_usage");
            if (double.IsNaN(total) || double.IsNaN(used)) return null;
            return new UsageWindow
            {
                Kind = UsageKind.Monthly,
                Slot = "credits",
                UsedPercent = total > 0 ? Math.Max(0, Math.Min(100, used / total * 100d)) : (double?)null,
                Note = string.Format(CultureInfo.InvariantCulture, "${0:0.00} left", Math.Max(0, total - used))
            };
        }
    }

    // Gemini CLI quota: ~/.gemini/oauth_creds.json, refresh with the CLI's own OAuth client
    // (read from the installed @google/gemini-cli package), loadCodeAssist -> project,
    // retrieveUserQuota -> per-model buckets. The refreshed token is kept in memory only.
    internal static class GeminiQuota
    {
        private const string Api = "https://cloudcode-pa.googleapis.com/v1internal:";
        private static string _memToken;
        private static DateTimeOffset _memExpiry;
        private static string _memSourceRefresh;

        public static async Task<UsageResult> FetchAsync(string credsPath, CancellationToken ct)
        {
            string access, refresh;
            DateTimeOffset expiry;
            using (var doc = JsonDocument.Parse(File.ReadAllText(credsPath)))
            {
                var r = doc.RootElement;
                access = UsageParsers.GetString(r, "access_token");
                refresh = UsageParsers.GetString(r, "refresh_token");
                double exp = KeyHelper.Num(r, "expiry_date", 0);
                expiry = KeyHelper.FromEpoch(exp) ?? DateTimeOffset.MinValue;
            }

            if (_memToken != null && _memSourceRefresh == refresh && _memExpiry > DateTimeOffset.UtcNow.AddMinutes(2))
            {
                access = _memToken;
                expiry = _memExpiry;
            }

            if (string.IsNullOrEmpty(access) || expiry <= DateTimeOffset.UtcNow.AddMinutes(1))
            {
                if (string.IsNullOrEmpty(refresh)) return UsageResult.Fail(UsageStatus.AuthExpired);
                var refreshed = await RefreshAsync(refresh, ct).ConfigureAwait(false);
                if (refreshed.token == null) return UsageResult.Fail(UsageStatus.AuthExpired);
                access = _memToken = refreshed.token;
                _memExpiry = refreshed.expiry;
                _memSourceRefresh = refresh;
            }

            string project = null, plan = null;
            using (var res = await PostAsync("loadCodeAssist", access, "{\"metadata\":{\"ideType\":\"GEMINI_CLI\",\"pluginType\":\"GEMINI\"}}", ct).ConfigureAwait(false))
            {
                var fail = ExtraHelper.FromStatus(res);
                if (fail != null) return fail;
                if (res.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
                    project = UsageParsers.GetString(doc.RootElement, "cloudaicompanionProject");
                    if (doc.RootElement.TryGetProperty("paidTier", out var pt)) plan = UsageParsers.GetString(pt, "name");
                    if (plan == null && doc.RootElement.TryGetProperty("currentTier", out var ctier))
                    {
                        string id = UsageParsers.GetString(ctier, "id");
                        plan = id == "standard-tier" ? "Paid" : id == "free-tier" ? "Free" : id == "legacy-tier" ? "Legacy" : null;
                    }
                }
            }

            string body = string.IsNullOrEmpty(project) ? "{}" : JsonSerializer.Serialize(new { project });
            using (var res = await PostAsync("retrieveUserQuota", access, body, ct).ConfigureAwait(false))
            {
                var fail = ExtraHelper.FromStatus(res);
                if (fail != null) return fail;
                if (!res.IsSuccessStatusCode) return UsageResult.Fail(UsageStatus.Error);
                var windows = ParseQuota(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
                return windows.Count == 0 ? UsageResult.Fail(UsageStatus.NoPlan) : UsageResult.Ok(windows, plan);
            }
        }

        public static List<UsageWindow> ParseQuota(string json)
        {
            // lowest remaining per tier: Pro, Flash, Flash Lite
            var best = new Dictionary<string, (double rem, DateTimeOffset? reset)>();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("buckets", out var buckets) && buckets.ValueKind == JsonValueKind.Array)
            {
                foreach (var b in buckets.EnumerateArray())
                {
                    string model = (UsageParsers.GetString(b, "modelId") ?? string.Empty).ToLowerInvariant();
                    double rem = KeyHelper.Num(b, "remainingFraction");
                    if (double.IsNaN(rem)) continue;
                    string tier = model.Contains("flash-lite") || model.Contains("flash_lite") ? "Flash Lite" : model.Contains("flash") ? "Flash" : model.Contains("pro") ? "Pro" : null;
                    if (tier == null) continue;
                    var reset = UsageParsers.ParseDate(UsageParsers.GetString(b, "resetTime"));
                    if (!best.TryGetValue(tier, out var cur) || rem < cur.rem) best[tier] = (rem, reset);
                }
            }
            var list = new List<UsageWindow>();
            foreach (string tier in new[] { "Pro", "Flash", "Flash Lite" })
            {
                if (!best.TryGetValue(tier, out var v)) continue;
                list.Add(new UsageWindow
                {
                    Kind = UsageKind.FiveHour,
                    Slot = "name:" + tier,
                    UsedPercent = Math.Max(0, Math.Min(100, (1 - Math.Max(0, Math.Min(1, v.rem))) * 100d)),
                    ResetsAt = v.reset
                });
            }
            return list;
        }

        private static async Task<HttpResponseMessage> PostAsync(string method, string token, string json, CancellationToken ct)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, Api + method) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await ProviderHelper.Client.SendAsync(req, ct).ConfigureAwait(false);
        }

        private static async Task<(string token, DateTimeOffset expiry)> RefreshAsync(string refreshToken, CancellationToken ct)
        {
            var client = FindOAuthClient();
            if (client.id == null) return (null, default);
            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                { "client_id", client.id },
                { "client_secret", client.secret },
                { "refresh_token", refreshToken },
                { "grant_type", "refresh_token" }
            });
            using var res = await ProviderHelper.Client.PostAsync("https://oauth2.googleapis.com/token", form, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return (null, default);
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
            string tok = UsageParsers.GetString(doc.RootElement, "access_token");
            double secs = KeyHelper.Num(doc.RootElement, "expires_in", 3000);
            return (tok, DateTimeOffset.UtcNow.AddSeconds(secs));
        }

        private static (string id, string secret) _client;

        // OAUTH_CLIENT_ID / OAUTH_CLIENT_SECRET from the installed Gemini CLI (oauth2.js or bundle)
        private static (string id, string secret) FindOAuthClient()
        {
            if (_client.id != null) return _client;
            string envId = ExtraHelper.Env("GEMINI_OAUTH_CLIENT_ID"), envSecret = ExtraHelper.Env("GEMINI_OAUTH_CLIENT_SECRET");
            if (envId != null && envSecret != null) return _client = (envId, envSecret);
            try
            {
                var roots = new List<string>
                {
                    ProviderHelper.ResolvePath(@"%APPDATA%\npm\node_modules\@google\gemini-cli"),
                    ProviderHelper.ResolvePath(@"%LOCALAPPDATA%\pnpm\global\5\node_modules\@google\gemini-cli"),
                    ProviderHelper.ResolvePath(@"%USERPROFILE%\.bun\install\global\node_modules\@google\gemini-cli")
                };
                var idRx = new Regex("OAUTH_CLIENT_ID\\s*=\\s*['\"]([^'\"]+)['\"]");
                var secRx = new Regex("OAUTH_CLIENT_SECRET\\s*=\\s*['\"]([^'\"]+)['\"]");
                foreach (string root in roots.Where(Directory.Exists))
                {
                    foreach (string file in Directory.EnumerateFiles(root, "*.js", SearchOption.AllDirectories))
                    {
                        if (new FileInfo(file).Length > 20 * 1024 * 1024) continue;
                        string name = Path.GetFileName(file);
                        if (!name.Equals("oauth2.js", StringComparison.OrdinalIgnoreCase) && !file.Contains(Path.DirectorySeparatorChar + "bundle")) continue;
                        string text = File.ReadAllText(file);
                        var m1 = idRx.Match(text);
                        var m2 = secRx.Match(text);
                        if (m1.Success && m2.Success) return _client = (m1.Groups[1].Value, m2.Groups[1].Value);
                    }
                }
            }
            catch { }
            return (null, null);
        }
    }
}
