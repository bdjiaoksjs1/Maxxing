using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maxxing.Models;

namespace Maxxing.Services;

/// <summary>
/// AI 额度扩展引擎：按 CodexBar 的公开实现思路，读取 Codex、Gemini、豆包方舟的实时额度，
/// 并把 WorkBuddy、DeepSeek、豆包手账统一成 ProviderQuota 供页面与任务栏胶囊使用。
/// 网络探测结果在内存和磁盘缓存 5 分钟，手动刷新会立即重新请求。
/// </summary>
public static class AiQuotaService
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        try { c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Maxxing/3.0"); } catch { }
        return c;
    }

    public static string CachePath => Path.Combine(Storage.DataDir, "ai-quota-cache.json");
    public static string CodexAuthPath
    {
        get
        {
            string home = Environment.GetEnvironmentVariable("CODEX_HOME")?.Trim() ?? "";
            if (home.Length == 0) home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            return Path.Combine(home, "auth.json");
        }
    }
    public static string CodexConfigPath => Path.Combine(Path.GetDirectoryName(CodexAuthPath) ?? "", "config.toml");
    public static string GeminiCredsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "oauth_creds.json");

    // ==================== 缓存 ====================

    public static List<NetworkQuotaResult> LoadCache()
    {
        try
        {
            if (File.Exists(CachePath))
                return JsonSerializer.Deserialize<List<NetworkQuotaResult>>(File.ReadAllText(CachePath)) ?? new();
        }
        catch { }
        return new();
    }

    private static void SaveCache(List<NetworkQuotaResult> list)
    {
        try
        {
            Directory.CreateDirectory(Storage.DataDir);
            AtomicFile.WriteAllText(CachePath, JsonSerializer.Serialize(list, JsonOpt));
        }
        catch { }
    }

    // ==================== 刷新入口 ====================

    /// <summary>真正会用凭据联网查询额度的平台。所有显示 Key 输入框的平台都必须在这里。</summary>
    public static readonly string[] LiveFetchIds =
    {
        "codex", "gemini", "doubao", "claude", "copilot", "cursor",
        "kimi", "openrouter", "deepseek", "minimax", "zhipu", "grok",
    };

    public static bool HasLiveFetch(string id) =>
        LiveFetchIds.Contains(id, StringComparer.OrdinalIgnoreCase);

    public static async Task<List<NetworkQuotaResult>> RefreshNetworkAsync(bool force, CancellationToken ct = default)
    {
        var cache = LoadCache();
        if (!force && cache.Count > 0 && cache.All(c => !c.IsStale && DateTime.Now - c.FetchedAt < CacheTtl && c.FetchedAt <= DateTime.Now.AddMinutes(1)))
            return cache;

        NetworkQuotaResult? Cached(string id) => cache.FirstOrDefault(c => c.Id == id && c.State == QuotaState.Ok);
        var tasks = new[]
        {
            FetchCodexAsync(Cached("codex"), ct),
            FetchGeminiAsync(Cached("gemini"), ct),
            FetchDoubaoAsync(Cached("doubao-ark"), ct),
            FetchClaudeAsync(Cached("claude"), ct),
            FetchCopilotAsync(Cached("copilot"), ct),
            FetchCursorAsync(Cached("cursor"), ct),
            FetchKimiAsync(Cached("kimi"), ct),
            FetchOpenRouterAsync(Cached("openrouter"), ct),
            FetchDeepSeekAsync(Cached("deepseek"), ct),
            FetchMinimaxAsync(Cached("minimax"), ct),
            FetchZhipuAsync(Cached("zhipu"), ct),
            FetchGrokAsync(Cached("grok"), ct),
        };
        var results = (await Task.WhenAll(tasks)).ToList();
        SaveCache(results);
        return results;
    }

    private static NetworkQuotaResult Failed(string id, string status, string hint) => new()
    {
        Id = id, FetchedAt = DateTime.Now, State = QuotaState.Error, StatusText = status, Hint = hint,
    };

    private static NetworkQuotaResult Offline(string id, string status, string hint) => new()
    {
        Id = id, FetchedAt = DateTime.Now, State = QuotaState.NotConfigured, StatusText = status, Hint = hint,
    };

    internal static NetworkQuotaResult WithCache(NetworkQuotaResult cached, DateTime now, string reason)
    {
        var copy = JsonSerializer.Deserialize<NetworkQuotaResult>(JsonSerializer.Serialize(cached, JsonOpt), JsonOpt)!;
        // 保留原始抓取时间，绝不把旧缓存改写成“刚刚更新”；界面据此显示真实的缓存时刻。
        copy.FetchedAt = cached.FetchedAt;
        copy.IsStale = copy.State == QuotaState.Ok;
        if (copy.State == QuotaState.Ok) copy.StatusText = "缓存";
        copy.Hint = $"暂时无法刷新：{reason}（显示 {cached.FetchedAt:MM-dd HH:mm} 的缓存）";
        return copy;
    }

    // ==================== Codex ====================

    private static async Task<NetworkQuotaResult> FetchCodexAsync(NetworkQuotaResult? cached, CancellationToken ct)
    {
        string id = "codex";
        string cfgToken = AiQuotaConfig.Get("codex")?.ApiKey?.Trim() ?? "";
        string accessToken = "", accountId = "";
        if (cfgToken.Length > 0)
        {
            accessToken = cfgToken;
            accountId = AiQuotaConfig.ExtraFor("codex");
        }
        else
        {
            if (!File.Exists(CodexAuthPath))
                return Offline(id, "未登录", "在 Codex 中登录 ChatGPT，或点击此卡片粘贴 Access Token");
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(CodexAuthPath));
                var root = doc.RootElement;
                if (root.TryGetProperty("tokens", out var tokens) && tokens.ValueKind == JsonValueKind.Object)
                {
                    accessToken = Str(tokens, "access_token");
                    accountId = Str(tokens, "account_id");
                }
                if (accessToken.Length == 0) accessToken = Str(root, "access_token");
                if (accountId.Length == 0) accountId = Str(root, "account_id");
            }
            catch (Exception ex)
            {
                return cached != null ? WithCache(cached, DateTime.Now, "凭据文件读取失败") : Failed(id, "读取失败", "auth.json 无法解析：" + Short(ex.Message));
            }
        }
        if (accessToken.Length == 0)
            return cached != null ? WithCache(cached, DateTime.Now, "凭据缺少令牌") : Offline(id, "未登录", "auth.json 里没有 ChatGPT 登录令牌，可点击此卡片手动粘贴");

        string baseUrl = ResolveCodexBaseUrl();
        string url = baseUrl.Contains("/backend-api", StringComparison.OrdinalIgnoreCase)
            ? baseUrl.TrimEnd('/') + "/wham/usage"
            : baseUrl.TrimEnd('/') + "/api/codex/usage";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + accessToken);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            if (accountId.Length > 0) req.Headers.TryAddWithoutValidation("ChatGPT-Account-Id", accountId);
            using var resp = await Http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                return cached != null ? WithCache(cached, DateTime.Now, "登录已过期") : Failed(id, "登录已过期", "Access Token 无效或已过期，点击此平台重新填写");
            if (!resp.IsSuccessStatusCode)
                return cached != null ? WithCache(cached, DateTime.Now, $"HTTP {(int)resp.StatusCode}") : Failed(id, "接口错误", $"Codex 接口返回 HTTP {(int)resp.StatusCode}，稍后会自动重试");
            var res = ParseCodexUsage(body);
            res.FetchedAt = DateTime.Now;
            return res;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return cached != null ? WithCache(cached, DateTime.Now, Short(ex.Message)) : Failed(id, "网络不可用", "暂时连不上 Codex，稍后会自动重试：" + Short(ex.Message));
        }
    }

    public static string ResolveCodexBaseUrl()
    {
        try
        {
            if (File.Exists(CodexConfigPath))
            {
                foreach (var raw in File.ReadAllLines(CodexConfigPath))
                {
                    string line = raw.Split('#')[0].Trim();
                    var m = Regex.Match(line, @"^chatgpt_base_url\s*=\s*['""]?([^'""]+)['""]?$");
                    if (m.Success) return m.Groups[1].Value.Trim();
                }
            }
        }
        catch { }
        return "https://chatgpt.com/backend-api/";
    }

    public static NetworkQuotaResult ParseCodexUsage(string jsonJson)
    {
        var res = new NetworkQuotaResult { Id = "codex", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时", DetailLine = "ChatGPT Codex 官方额度接口" };
        using var doc = JsonDocument.Parse(jsonJson);
        var root = doc.RootElement;
        string plan = Str(root, "plan_type");
        res.Plan = FormatPlan(plan);
        if (root.TryGetProperty("rate_limit", out var rl) && rl.ValueKind == JsonValueKind.Object)
        {
            foreach (var (key, label) in new[] { ("primary_window", ""), ("secondary_window", "") })
            {
                if (!rl.TryGetProperty(key, out var w) || w.ValueKind != JsonValueKind.Object) continue;
                double used = Num(w, "used_percent") ?? 0;
                double usedClamped = Math.Clamp(used, 0, 100);
                long windowSec = (long)(Num(w, "limit_window_seconds") ?? 0);
                long resetSec = (long)(Num(w, "reset_at") ?? 0);
                DateTime? resetAt = resetSec > 0 ? FromUnix(resetSec) : null;
                string wl = WindowLabel(windowSec);
                if (label.Length > 0) wl = wl == "额度" ? label : label + " · " + wl;
                res.Windows.Add(new QuotaWindow
                {
                    Label = wl, HasPercent = true, UsedPercent = usedClamped, RemainingPercent = 100 - usedClamped,
                    ResetAt = resetAt, Detail = windowSec > 0 ? WindowLabel(windowSec) : "",
                });
            }
        }
        if (root.TryGetProperty("credits", out var cr) && cr.ValueKind == JsonValueKind.Object)
        {
            bool unlimited = cr.TryGetProperty("unlimited", out var u) && u.ValueKind == JsonValueKind.True;
            bool hasCredits = cr.TryGetProperty("has_credits", out var hc) && hc.ValueKind == JsonValueKind.True;
            double? balance = Num(cr, "balance");
            if (unlimited) res.DetailLine += " ·  Credits 不限";
            else if (hasCredits && balance.HasValue) res.DetailLine += $" · Credits ${balance.Value:0.##}";
        }
        if (res.Windows.Count > 0)
        {
            var primary = res.Windows.FirstOrDefault(w => w.Label.Contains("5 小时")) ?? res.Windows[0];
            res.Headline = $"{primary.RemainingPercent:0.#}%";
            res.HeadlineLabel = "剩余";
            res.Percent = primary.RemainingPercent;
        }
        else if (root.TryGetProperty("credits", out var cr2) && cr2.ValueKind == JsonValueKind.Object)
        {
            bool unlimited = cr2.TryGetProperty("unlimited", out var u2) && u2.ValueKind == JsonValueKind.True;
            double? balance = Num(cr2, "balance");
            if (unlimited) { res.Headline = "不限"; res.HeadlineLabel = "Credits"; }
            else if (balance.HasValue) { res.Headline = $"${balance.Value:0.##}"; res.HeadlineLabel = "Credits"; }
            else { res.State = QuotaState.NotConfigured; res.StatusText = "无额度数据"; res.Hint = "接口没有返回额度窗口"; }
        }
        else
        {
            res.State = QuotaState.NotConfigured;
            res.StatusText = "无额度数据";
            res.Hint = "接口没有返回额度窗口";
        }
        return res;
    }

    public static string WindowLabel(long windowSeconds)
    {
        if (windowSeconds <= 0) return "额度";
        double minutes = windowSeconds / 60.0;
        if (minutes <= 300) return "5 小时";
        if (minutes <= 1440) return "24 小时";
        if (minutes <= 10080) return "每周";
        if (minutes >= 43200) return "每月";
        return $"{minutes / 60:0.#} 小时";
    }

    private static string FormatPlan(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return raw.ToLowerInvariant() switch
        {
            "plus" => "Plus",
            "pro" => "Pro",
            "team" => "Team",
            "business" => "Business",
            "enterprise" => "Enterprise",
            "free" => "Free",
            "guest" => "Guest",
            "go" => "Go",
            "edu" => "Edu",
            "education" => "Education",
            "free_workspace" => "Free Workspace",
            _ => raw,
        };
    }

    // ==================== Gemini (Gemini CLI) ====================

    private static async Task<NetworkQuotaResult> FetchGeminiAsync(NetworkQuotaResult? cached, CancellationToken ct)
    {
        string id = "gemini";
        string cfgToken = AiQuotaConfig.Get("gemini")?.ApiKey?.Trim() ?? "";
        string accessToken = "", refreshToken = "", idToken = "";
        DateTime? expiry = null;
        bool needRefresh = false;
        if (cfgToken.Length > 0)
        {
            accessToken = cfgToken;
        }
        else
        {
            if (!File.Exists(GeminiCredsPath))
                return Offline(id, "未登录", "运行 gemini 登录，或点击此卡片粘贴 Access Token");
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(GeminiCredsPath));
                var root = doc.RootElement;
                accessToken = Str(root, "access_token");
                refreshToken = Str(root, "refresh_token");
                idToken = Str(root, "id_token");
                if (root.TryGetProperty("expiry_date", out var exp) && exp.ValueKind == JsonValueKind.Number && exp.TryGetDouble(out double ms))
                    expiry = FromUnix((long)ms);
            }
            catch (Exception ex)
            {
                return cached != null ? WithCache(cached, DateTime.Now, "凭据文件读取失败") : Failed(id, "读取失败", "oauth_creds.json 无法解析：" + Short(ex.Message));
            }
            needRefresh = accessToken.Length == 0 || (expiry.HasValue && expiry.Value < DateTime.Now.AddSeconds(60));
        }
        if (needRefresh)
        {
            if (refreshToken.Length == 0)
                return cached != null ? WithCache(cached, DateTime.Now, "登录已过期") : Failed(id, "登录已过期", "运行 gemini 重新登录 Google 账号");
            var client = FindGeminiOAuthClient();
            if (client == null)
                return cached != null ? WithCache(cached, DateTime.Now, "令牌已过期") : Failed(id, "需要重新登录", "Gemini CLI 登录已过期，运行 gemini 重新登录");
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token");
                req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = client.Value.Id, ["client_secret"] = client.Value.Secret,
                    ["refresh_token"] = refreshToken, ["grant_type"] = "refresh_token",
                });
                using var resp = await Http.SendAsync(req, ct);
                string body = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                    return cached != null ? WithCache(cached, DateTime.Now, "刷新令牌失败") : Failed(id, "登录已过期", "运行 gemini 重新登录 Google 账号");
                using var doc = JsonDocument.Parse(body);
                string? nt = doc.RootElement.TryGetProperty("access_token", out var at) ? at.GetString() : null;
                if (string.IsNullOrEmpty(nt))
                    return cached != null ? WithCache(cached, DateTime.Now, "刷新令牌失败") : Failed(id, "登录已过期", "运行 gemini 重新登录 Google 账号");
                accessToken = nt!;
                if (doc.RootElement.TryGetProperty("id_token", out var idt) && idt.ValueKind == JsonValueKind.String) idToken = idt.GetString() ?? idToken;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return cached != null ? WithCache(cached, DateTime.Now, Short(ex.Message)) : Failed(id, "网络不可用", "刷新 Gemini 登录令牌失败，稍后会自动重试");
            }
        }
        string email = ExtractJwtEmail(idToken);
        try
        {
            // 1) loadCodeAssist → project / tier
            string project = "";
            string plan = "";
            bool unsupported = false;
            using (var req = new HttpRequestMessage(HttpMethod.Post, "https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist"))
            {
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + accessToken);
                req.Content = new StringContent("{\"metadata\":{\"ideType\":\"GEMINI_CLI\",\"pluginType\":\"GEMINI\"}}", Encoding.UTF8, "application/json");
                using var resp = await Http.SendAsync(req, ct);
                string body = await resp.Content.ReadAsStringAsync(ct);
                if (resp.IsSuccessStatusCode)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(body);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("cloudaicompanionProject", out var pr))
                        {
                            if (pr.ValueKind == JsonValueKind.String) project = pr.GetString() ?? "";
                            else if (pr.ValueKind == JsonValueKind.Object)
                            {
                                project = Str(pr, "id");
                                if (project.Length == 0) project = Str(pr, "projectId");
                            }
                        }
                        if (root.TryGetProperty("paidTier", out var pt) && pt.ValueKind == JsonValueKind.Object)
                            plan = Str(pt, "name");
                        if (plan.Length == 0 && root.TryGetProperty("currentTier", out var ctier) && ctier.ValueKind == JsonValueKind.Object)
                        {
                            string tid = Str(ctier, "id");
                            plan = tid switch { "free-tier" => "Free", "standard-tier" => "Paid", "legacy-tier" => "Legacy", _ => tid };
                        }
                        if (root.TryGetProperty("ineligibleTiers", out var inel) && inel.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var t in inel.EnumerateArray())
                            {
                                string rc = Str(t, "reasonCode");
                                if (rc.Contains("UNSUPPORTED_CLIENT", StringComparison.OrdinalIgnoreCase)) unsupported = true;
                            }
                        }
                    }
                    catch { }
                }
                else if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    return cached != null ? WithCache(cached, DateTime.Now, "登录已过期") : Failed(id, "登录已过期", "运行 gemini 重新登录 Google 账号");
                }
            }
            if (unsupported && plan.Length == 0)
                return cached != null ? WithCache(cached, DateTime.Now, "个人额度接口已停止") : Failed(id, "接口已停止", "Google 已停止该账号的 Gemini CLI 个人额度接口，可改用 Antigravity");

            // 2) retrieveUserQuota
            using var qreq = new HttpRequestMessage(HttpMethod.Post, "https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuota");
            qreq.Headers.TryAddWithoutValidation("Authorization", "Bearer " + accessToken);
            qreq.Content = new StringContent(project.Length > 0 ? $"{{\"project\":\"{project.Replace("\"", "")}\"}}" : "{}", Encoding.UTF8, "application/json");
            using var qresp = await Http.SendAsync(qreq, ct);
            string qbody = await qresp.Content.ReadAsStringAsync(ct);
            if (!qresp.IsSuccessStatusCode)
            {
                if (qresp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                    return cached != null ? WithCache(cached, DateTime.Now, "登录已过期") : Failed(id, "登录已过期", "运行 gemini 重新登录 Google 账号");
                string lower = qbody.ToLowerInvariant();
                if (lower.Contains("unsupported_client") || lower.Contains("ineligible") || lower.Contains("migrate") && lower.Contains("antigravity"))
                    return cached != null ? WithCache(cached, DateTime.Now, "个人额度接口已停止") : Failed(id, "接口已停止", "Google 已停止该账号的 Gemini CLI 个人额度接口，可改用 Antigravity");
                return cached != null ? WithCache(cached, DateTime.Now, $"HTTP {(int)qresp.StatusCode}") : Failed(id, "接口错误", $"Gemini 额度接口返回 HTTP {(int)qresp.StatusCode}，稍后会自动重试");
            }
            var res = ParseGeminiQuota(qbody, email, plan);
            res.FetchedAt = DateTime.Now;
            return res;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return cached != null ? WithCache(cached, DateTime.Now, Short(ex.Message)) : Failed(id, "网络不可用", "暂时连不上 Gemini，稍后会自动重试：" + Short(ex.Message));
        }
    }

    public static NetworkQuotaResult ParseGeminiQuota(string json, string email = "", string plan = "")
    {
        var res = new NetworkQuotaResult
        {
            Id = "gemini", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            Plan = plan, DetailLine = (email.Length > 0 ? email + " · " : "") + "Google Gemini 每日额度",
        };
        using var doc = JsonDocument.Parse(json);
        var quotas = new Dictionary<string, (double Fraction, DateTime? Reset)>(StringComparer.OrdinalIgnoreCase);
        if (doc.RootElement.TryGetProperty("buckets", out var buckets) && buckets.ValueKind == JsonValueKind.Array)
        {
            foreach (var b in buckets.EnumerateArray())
            {
                if (b.ValueKind != JsonValueKind.Object) continue;
                string mid = Str(b, "modelId");
                if (mid.Length == 0) continue;
                double? frac = Num(b, "remainingFraction");
                if (!frac.HasValue) continue;
                DateTime? reset = null;
                string rs = Str(b, "resetTime");
                if (rs.Length > 0 && DateTimeOffset.TryParse(rs, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)) reset = dto.LocalDateTime;
                if (!quotas.TryGetValue(mid, out var old) || frac.Value < old.Fraction) quotas[mid] = (Math.Clamp(frac.Value, 0, 1), reset);
            }
        }
        if (quotas.Count == 0)
        {
            res.State = QuotaState.NotConfigured;
            res.StatusText = "无额度数据";
            res.Hint = "Gemini 接口没有返回额度桶";
            return res;
        }
        var ordered = quotas.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var usedModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddTier(string label, Func<string, bool> match, bool required)
        {
            var hit = ordered.Where(k => match(k.Key) && !usedModels.Contains(k.Key)).OrderBy(k => k.Value.Fraction).FirstOrDefault();
            if (hit.Key == null)
            {
                if (required) return;
                return;
            }
            usedModels.Add(hit.Key);
            double remain = hit.Value.Fraction * 100;
            res.Windows.Add(new QuotaWindow
            {
                Label = label, HasPercent = true, RemainingPercent = remain, UsedPercent = 100 - remain,
                ResetAt = hit.Value.Reset, Detail = TrimModel(hit.Key),
            });
        }
        AddTier("Pro", k => k.Contains("pro", StringComparison.OrdinalIgnoreCase), true);
        AddTier("Flash", k => k.Contains("flash", StringComparison.OrdinalIgnoreCase) && !k.Contains("lite", StringComparison.OrdinalIgnoreCase), false);
        AddTier("Flash Lite", k => k.Contains("lite", StringComparison.OrdinalIgnoreCase), false);
        foreach (var k in ordered)
        {
            if (res.Windows.Count >= 3) break;
            if (usedModels.Contains(k.Key)) continue;
            usedModels.Add(k.Key);
            double remain = k.Value.Fraction * 100;
            res.Windows.Add(new QuotaWindow
            {
                Label = TrimModel(k.Key), HasPercent = true, RemainingPercent = remain, UsedPercent = 100 - remain,
                ResetAt = k.Value.Reset, Detail = TrimModel(k.Key),
            });
        }
        var lowest = res.Windows.OrderBy(w => w.RemainingPercent).First();
        res.Headline = $"{lowest.RemainingPercent:0.#}%";
        res.HeadlineLabel = res.Windows.Count > 1 ? "最低剩余" : "剩余";
        res.Percent = lowest.RemainingPercent;
        return res;
    }

    private static string TrimModel(string modelId)
    {
        string s = modelId.Replace("gemini-", "", StringComparison.OrdinalIgnoreCase);
        return s.Length > 26 ? s[..26] + "…" : s;
    }

    private static (string Id, string Secret)? FindGeminiOAuthClient()
    {
        string cid = Environment.GetEnvironmentVariable("GEMINI_OAUTH_CLIENT_ID") ?? "";
        string csec = Environment.GetEnvironmentVariable("GEMINI_OAUTH_CLIENT_SECRET") ?? "";
        if (cid.Length > 0 && csec.Length > 0) return (cid, csec);
        string path = Environment.GetEnvironmentVariable("GEMINI_OAUTH2_JS_PATH") ?? "";
        var candidates = new List<string>();
        if (path.Length > 0) candidates.Add(path);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.AddRange(new[]
        {
            Path.Combine(appData, "npm", "node_modules", "@google", "gemini-cli", "node_modules", "@google", "gemini-cli-core", "dist", "src", "code_assist", "oauth2.js"),
            Path.Combine(appData, "npm", "node_modules", "@google", "gemini-cli-core", "dist", "src", "code_assist", "oauth2.js"),
            Path.Combine(appData, "npm", "bundle", "gemini.js"),
            Path.Combine(local, "npm", "node_modules", "@google", "gemini-cli", "node_modules", "@google", "gemini-cli-core", "dist", "src", "code_assist", "oauth2.js"),
        });
        foreach (var file in candidates)
        {
            try
            {
                if (!File.Exists(file)) continue;
                string text = File.ReadAllText(file);
                var m1 = Regex.Match(text, @"OAUTH_CLIENT_ID\s*=\s*['""]([\w\-.]+)['""]");
                var m2 = Regex.Match(text, @"OAUTH_CLIENT_SECRET\s*=\s*['""]([\w\-]+)['""]");
                if (m1.Success && m2.Success) return (m1.Groups[1].Value, m2.Groups[1].Value);
            }
            catch { }
        }
        return null;
    }

    private static string ExtractJwtEmail(string jwt)
    {
        try
        {
            var parts = jwt.Split('.');
            if (parts.Length < 2) return "";
            string p = parts[1].Replace('-', '+').Replace('_', '/');
            while (p.Length % 4 != 0) p += "=";
            var bytes = Convert.FromBase64String(p);
            using var doc = JsonDocument.Parse(bytes);
            return Str(doc.RootElement, "email");
        }
        catch { return ""; }
    }

    // ==================== 豆包 / 火山方舟 ====================

    private static async Task<NetworkQuotaResult> FetchDoubaoAsync(NetworkQuotaResult? cached, CancellationToken ct)
    {
        string id = "doubao-ark";
        var notes = new List<string>();

        // 方式 A：arkcli usage plan --format json（CodexBar 同款）
        string? arkcli = FindArkcli();
        if (arkcli != null)
        {
            try
            {
                var (code, stdout, stderr) = await RunProcessAsync(arkcli, new[] { "usage", "plan", "--format", "json" }, 15000, ct);
                if (code == 0 && stdout.TrimStart().StartsWith("{"))
                {
                    var r = ParseArkcliUsage(stdout);
                    if (r.State == QuotaState.Ok) { r.FetchedAt = DateTime.Now; return r; }
                    if (r.Hint.Length > 0) notes.Add(r.Hint);
                }
                else
                {
                    string err = (stderr + " " + stdout).Trim();
                    if (err.Contains("not logged in", StringComparison.OrdinalIgnoreCase) || err.Contains("login", StringComparison.OrdinalIgnoreCase))
                        notes.Add("arkcli 未登录");
                }
            }
            catch { }
        }

        // 方式 B：ARK_API_KEY 请求头探测（优先使用本机手动配置的 Key，其次环境变量）
        bool explicitKey = (AiQuotaConfig.Get("doubao")?.ApiKey?.Trim() ?? "").Length > 0;
        bool unauthorized = false, keyValidNoPlan = false;
        string apiKey = AiQuotaConfig.ApiKeyFor("doubao", "ARK_API_KEY", "ARK_CODING_API_KEY");
        if (apiKey.Length > 0)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://ark.cn-beijing.volces.com/api/coding/v3/chat/completions");
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
                req.Content = new StringContent("{\"model\":\"ark-code-latest\",\"max_tokens\":1,\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}", Encoding.UTF8, "application/json");
                using var resp = await Http.SendAsync(req, ct);
                string body = await resp.Content.ReadAsStringAsync(ct);
                if (resp.StatusCode == System.Net.HttpStatusCode.OK || resp.StatusCode == (System.Net.HttpStatusCode)429)
                {
                    string? limitRaw = Header(resp, "x-ratelimit-limit-requests");
                    string? remRaw = Header(resp, "x-ratelimit-remaining-requests");
                    if (int.TryParse(limitRaw, out int limit) && limit > 0 && int.TryParse(remRaw, out int remain))
                    {
                        int rem = Math.Clamp(remain, 0, limit);
                        double used = (limit - rem) * 100.0 / limit;
                        var r = new NetworkQuotaResult
                        {
                            Id = id, FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时", Plan = "Coding Plan",
                            Headline = $"{100 - used:0.#}%", HeadlineLabel = "剩余", Percent = 100 - used,
                            DetailLine = "火山方舟 Ark 请求额度",
                            Windows = { new QuotaWindow { Label = "请求额度", HasPercent = true, UsedPercent = used, RemainingPercent = 100 - used,
                                ResetAt = ParseResetHeader(Header(resp, "x-ratelimit-reset-requests")), Detail = $"{rem} / {limit} 次" } },
                        };
                        return r;
                    }
                    notes.Add("当前 ARK_API_KEY 没有返回请求额度（不是 Coding Plan Key）");
                }
                else if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    unauthorized = true;
                    notes.Add("方舟 API Key 无效或已过期");
                }
                else if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    // 404 多半是 Key 可用但没开 Coding Plan / 探测模型不可用，再用 models 接口确认 Key 本身是否有效。
                    try
                    {
                        using var mreq = new HttpRequestMessage(HttpMethod.Get, "https://ark.cn-beijing.volces.com/api/coding/v3/models");
                        mreq.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
                        using var mresp = await Http.SendAsync(mreq, ct);
                        if (mresp.IsSuccessStatusCode)
                        {
                            keyValidNoPlan = true;
                            notes.Add("方舟 API Key 可用，但当前账号未开通 Coding Plan 或探测模型不支持套餐额度");
                        }
                        else notes.Add($"ARK_API_KEY 返回 HTTP {(int)resp.StatusCode}");
                    }
                    catch { notes.Add("ARK_API_KEY 返回 HTTP 404"); }
                }
                else
                {
                    notes.Add($"ARK_API_KEY 返回 HTTP {(int)resp.StatusCode}");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                notes.Add("ARK_API_KEY 网络失败：" + Short(ex.Message));
            }
        }

        if (cached != null && notes.Count > 0) return WithCache(cached, DateTime.Now, notes[0]);
        string detail = string.Join("；", notes.Distinct());
        if (explicitKey && detail.Length > 0)
            return Failed(id, unauthorized ? "未授权" : (keyValidNoPlan ? "无套餐额度" : "检测失败"),
                detail + "。请确认填写的是火山方舟 Coding Plan 的 ARK_API_KEY，或安装并登录 arkcli 读取套餐额度");
        string hint = detail.Length > 0
            ? detail + "。点击此卡片填写方舟 API Key，或安装并登录 arkcli（arkcli auth login）"
            : "点击此卡片填写方舟 Coding Plan 的 ARK_API_KEY，或安装并登录 arkcli（arkcli auth login）；也可以继续用手动记账";
        return Offline(id, "未配置", hint);
    }

    public static NetworkQuotaResult ParseArkcliUsage(string json)
    {
        var res = new NetworkQuotaResult
        {
            Id = "doubao-ark", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            DetailLine = "火山方舟 Ark CLI",
        };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("viewer", out var viewer) && viewer.ValueKind == JsonValueKind.Object)
        {
            string auth = Str(viewer, "auth_method").ToLowerInvariant();
            if (auth == "none")
            {
                res.State = QuotaState.NotConfigured; res.StatusText = "未登录"; res.Hint = "运行 arkcli auth login 登录火山方舟";
                return res;
            }
        }
        string planName = "";
        if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string product = Str(item, "product").ToLowerInvariant();
                string prefix = product switch
                {
                    "agent-plan" => "Agent · ", "agent-plan-team" => "Agent 团队 · ", "coding-plan-team" => "Coding 团队 · ",
                    "coding-plan" => "", _ => null!,
                };
                if (prefix == null) continue;
                if (item.TryGetProperty("subscribed", out var sub) && sub.ValueKind == JsonValueKind.False) continue;
                if (planName.Length == 0) planName = product switch
                {
                    "agent-plan" => "Agent Plan", "agent-plan-team" => "Agent Plan 团队", "coding-plan" => "Coding Plan",
                    "coding-plan-team" => "Coding Plan 团队", _ => "方舟套餐",
                };
                if (!item.TryGetProperty("periods", out var periods) || periods.ValueKind != JsonValueKind.Array) continue;
                foreach (var p in periods.EnumerateArray())
                {
                    if (p.ValueKind != JsonValueKind.Object) continue;
                    double? pct = Num(p, "percent");
                    if (!pct.HasValue) continue;
                    string rawLabel = Str(p, "label").ToLowerInvariant();
                    string label = prefix + rawLabel switch
                    {
                        "session" or "5-hour" or "five_hour" or "5h" => "5 小时",
                        "weekly" or "week" => "本周",
                        "monthly" or "month" => "本月",
                        "daily" or "day" => "今日",
                        _ => Str(p, "label"),
                    };
                    DateTime? resetAt = null;
                    if (p.TryGetProperty("reset_at", out var ra))
                    {
                        if (ra.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(ra.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                            resetAt = dto.LocalDateTime;
                        else if (ra.ValueKind == JsonValueKind.Number && ra.TryGetDouble(out double sec)) resetAt = FromUnix((long)sec);
                    }
                    double used = Math.Clamp(pct.Value, 0, 100);
                    res.Windows.Add(new QuotaWindow { Label = label, HasPercent = true, UsedPercent = used, RemainingPercent = 100 - used, ResetAt = resetAt });
                }
            }
        }
        if (res.Windows.Count == 0)
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "未订阅"; res.Hint = "没有找到有效的 Coding Plan / Agent Plan 额度";
            return res;
        }
        res.Plan = planName;
        var lowest = res.Windows.OrderBy(w => w.RemainingPercent).First();
        res.Headline = $"{lowest.RemainingPercent:0.#}%";
        res.HeadlineLabel = "最低剩余";
        res.Percent = lowest.RemainingPercent;
        return res;
    }

    private static string? FindArkcli()
    {
        try
        {
            string env = Environment.GetEnvironmentVariable("ARKCLI_PATH") ?? "";
            if (env.Length > 0 && File.Exists(env)) return env;
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var cands = new[]
            {
                Path.Combine(appData, "npm", "arkcli.cmd"),
                Path.Combine(home, ".local", "bin", "arkcli.exe"),
                Path.Combine(home, ".local", "bin", "arkcli.cmd"),
                Path.Combine(home, ".arkcli", "bin", "arkcli.exe"),
            };
            foreach (var c in cands) if (File.Exists(c)) return c;
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (var name in new[] { "arkcli.exe", "arkcli.cmd", "arkcli.bat" })
                {
                    string p = Path.Combine(dir.Trim(), name);
                    if (File.Exists(p)) return p;
                }
            }
        }
        catch { }
        return null;
    }

    private static async Task<(int Code, string StdOut, string StdErr)> RunProcessAsync(string file, string[] args, int timeoutMs, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = file, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (file.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            // .cmd 需要经 cmd.exe 解释；参数简单且固定，直接拼接即可。
            psi.FileName = "cmd.exe";
            psi.ArgumentList.Clear();
            psi.Arguments = $"/c \"\"{file}\" {string.Join(" ", args)}\"";
        }
        using var p = Process.Start(psi) ?? throw new IOException("无法启动 " + Path.GetFileName(file));
        var outTask = p.StandardOutput.ReadToEndAsync(ct);
        var errTask = p.StandardError.ReadToEndAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        return (p.ExitCode, await outTask, await errTask);
    }

    private static string? Header(HttpResponseMessage resp, string name)
    {
        if (resp.Headers.TryGetValues(name, out var vals)) return vals.FirstOrDefault();
        foreach (var h in resp.Headers) if (string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)) return h.Value.FirstOrDefault();
        return null;
    }

    public static DateTime? ParseResetHeader(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)) return dto.LocalDateTime;
        double sec = 0;
        foreach (Match m in Regex.Matches(s, @"(\d+(?:\.\d+)?)([dhms])"))
        {
            double n = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            sec += m.Groups[2].Value switch { "d" => n * 86400, "h" => n * 3600, "m" => n * 60, "s" => n, _ => 0 };
        }
        if (sec > 0) return DateTime.Now.AddSeconds(sec);
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double secs)) return DateTime.Now.AddSeconds(secs);
        return null;
    }

    // ==================== Claude Code ====================

    public static string ClaudeCredsPath
    {
        get
        {
            string dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")?.Trim() ?? "";
            if (dir.Length == 0)
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            return Path.Combine(dir, ".credentials.json");
        }
    }

    private static async Task<NetworkQuotaResult> FetchClaudeAsync(NetworkQuotaResult? cached, CancellationToken ct)
    {
        const string id = "claude";
        string cfgToken = AiQuotaConfig.Get("claude")?.ApiKey?.Trim() ?? "";
        string accessToken = cfgToken;
        if (accessToken.Length == 0)
        {
            if (!File.Exists(ClaudeCredsPath))
                return Offline(id, "未登录", "运行 claude 登录，或点击此卡片粘贴 Access Token");
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(ClaudeCredsPath));
                var root = doc.RootElement;
                var oauth = root.TryGetProperty("claudeAiOauth", out var o) && o.ValueKind == JsonValueKind.Object ? o : root;
                accessToken = Str(oauth, "accessToken");
                if (accessToken.Length == 0) accessToken = Str(oauth, "access_token");
            }
            catch (Exception ex)
            {
                return cached != null ? WithCache(cached, DateTime.Now, "凭据文件读取失败") : Failed(id, "读取失败", ".credentials.json 无法解析：" + Short(ex.Message));
            }
        }
        if (accessToken.Length == 0)
            return Offline(id, "未登录", "运行 claude 登录，或点击此卡片粘贴 Access Token");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + accessToken);
            req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            req.Headers.TryAddWithoutValidation("User-Agent", "claude-code/2.0.31");
            using var resp = await Http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                return cached != null ? WithCache(cached, DateTime.Now, "登录已过期") : Failed(id, "登录已过期", "运行 claude 重新登录 Anthropic 账号");
            if (!resp.IsSuccessStatusCode)
                return cached != null ? WithCache(cached, DateTime.Now, $"HTTP {(int)resp.StatusCode}") : Failed(id, "接口错误", $"Claude 额度接口返回 HTTP {(int)resp.StatusCode}，稍后会自动重试");
            var res = ParseClaudeUsage(body);
            res.FetchedAt = DateTime.Now;
            return res;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return cached != null ? WithCache(cached, DateTime.Now, Short(ex.Message)) : Failed(id, "网络不可用", "暂时连不上 Claude，稍后会自动重试：" + Short(ex.Message));
        }
    }

    public static NetworkQuotaResult ParseClaudeUsage(string json)
    {
        var res = new NetworkQuotaResult
        {
            Id = "claude", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            DetailLine = "Claude Code 官方额度接口",
        };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        void Add(string prop, string label)
        {
            if (!root.TryGetProperty(prop, out var w) || w.ValueKind != JsonValueKind.Object) return;
            double? used = Num(w, "utilization") ?? Num(w, "used_percent");
            if (!used.HasValue) return;
            double clamped = Math.Clamp(used.Value, 0, 100);
            res.Windows.Add(new QuotaWindow
            {
                Label = label, HasPercent = true, UsedPercent = clamped, RemainingPercent = 100 - clamped,
                ResetAt = ParseIso(Str(w, "resets_at")),
            });
        }
        Add("five_hour", "5 小时");
        Add("seven_day", "每周");
        Add("seven_day_sonnet", "Sonnet 每周");
        Add("seven_day_opus", "Opus 每周");
        if (res.Windows.Count == 0)
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无额度数据"; res.Hint = "Claude 接口没有返回额度窗口";
            return res;
        }
        var primary = res.Windows.FirstOrDefault(w => w.Label == "5 小时") ?? res.Windows[0];
        res.Headline = $"{primary.RemainingPercent:0.#}%";
        res.HeadlineLabel = "剩余";
        res.Percent = primary.RemainingPercent;
        return res;
    }

    // ==================== GitHub Copilot ====================

    private static string FindCopilotToken()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var file in new[]
        {
            Path.Combine(appData, "GitHub CLI", "hosts.yml"),
            Path.Combine(home, ".config", "github-copilot", "hosts.yml"),
        })
        {
            try
            {
                if (!File.Exists(file)) continue;
                foreach (var raw in File.ReadAllLines(file))
                {
                    var m = Regex.Match(raw, @"^\s*(?:oauth_token|token)\s*:\s*['""]?([A-Za-z0-9_\-]+)['""]?\s*$");
                    if (m.Success && m.Groups[1].Value.Length >= 16) return m.Groups[1].Value;
                }
            }
            catch { }
        }
        foreach (var key in new[] { "GH_TOKEN", "GITHUB_TOKEN" })
        {
            string v = (Environment.GetEnvironmentVariable(key) ?? "").Trim();
            if (v.Length >= 16) return v;
        }
        return "";
    }

    private static async Task<NetworkQuotaResult> FetchCopilotAsync(NetworkQuotaResult? cached, CancellationToken ct)
    {
        const string id = "copilot";
        string token = AiQuotaConfig.Get("copilot")?.ApiKey?.Trim() ?? "";
        if (token.Length == 0) token = FindCopilotToken();
        if (token.Length == 0)
            return Offline(id, "未登录", "运行 gh auth login，或点击此卡片粘贴 GitHub Token");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/copilot_internal/user");
            req.Headers.TryAddWithoutValidation("Authorization", "token " + token);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            req.Headers.TryAddWithoutValidation("Editor-Version", "vscode/1.96.0");
            req.Headers.TryAddWithoutValidation("Editor-Plugin-Version", "copilot-chat/0.24.0");
            req.Headers.TryAddWithoutValidation("User-Agent", "GitHubCopilotChat/0.24.0");
            using var resp = await Http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                return cached != null ? WithCache(cached, DateTime.Now, "未授权") : Failed(id, "未授权", "运行 gh auth login 或在 Copilot 插件中重新登录");
            if (!resp.IsSuccessStatusCode)
                return cached != null ? WithCache(cached, DateTime.Now, $"HTTP {(int)resp.StatusCode}") : Failed(id, "接口错误", $"GitHub Copilot 接口返回 HTTP {(int)resp.StatusCode}，稍后会自动重试");
            var res = ParseCopilotUsage(body);
            res.FetchedAt = DateTime.Now;
            return res;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return cached != null ? WithCache(cached, DateTime.Now, Short(ex.Message)) : Failed(id, "网络不可用", "暂时连不上 GitHub，稍后会自动重试：" + Short(ex.Message));
        }
    }

    public static NetworkQuotaResult ParseCopilotUsage(string json)
    {
        var res = new NetworkQuotaResult
        {
            Id = "copilot", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            DetailLine = "GitHub Copilot 官方额度接口",
        };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string planRaw = Str(root, "copilot_plan");
        res.Plan = planRaw.ToLowerInvariant() switch
        {
            "individual" => "Individual", "business" => "Business", "enterprise" => "Enterprise",
            "free" => "Free", _ => planRaw,
        };
        DateTime? reset = null;
        string resetRaw = Str(root, "quota_reset_date");
        if (resetRaw.Length > 0 && DateTime.TryParse(resetRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var rd))
            reset = rd.Date.AddDays(1);
        if (root.TryGetProperty("quota_snapshots", out var snaps) && snaps.ValueKind == JsonValueKind.Object)
        {
            void AddSnap(string prop, string label)
            {
                if (!snaps.TryGetProperty(prop, out var s) || s.ValueKind != JsonValueKind.Object) return;
                if (s.TryGetProperty("unlimited", out var u) && u.ValueKind == JsonValueKind.True)
                {
                    res.Windows.Add(new QuotaWindow { Label = label, HasPercent = false, Detail = "不限" });
                    return;
                }
                double? pct = Num(s, "percent_remaining");
                double? rem = Num(s, "remaining");
                double? ent = Num(s, "entitlement");
                if (!pct.HasValue && ent.HasValue && ent.Value > 0 && rem.HasValue)
                    pct = rem.Value / ent.Value * 100;
                if (!pct.HasValue) return;
                double remain = Math.Clamp(pct.Value, 0, 100);
                string detail = ent.HasValue && ent.Value > 0 && rem.HasValue ? $"{rem.Value:0} / {ent.Value:0} 次" : "";
                res.Windows.Add(new QuotaWindow
                {
                    Label = label, HasPercent = true, RemainingPercent = remain, UsedPercent = 100 - remain,
                    ResetAt = reset, Detail = detail,
                });
            }
            AddSnap("premium_interactions", "Premium 请求");
            AddSnap("chat", "Chat 请求");
        }
        var primary = res.Windows.FirstOrDefault(w => w.HasPercent);
        if (primary != null)
        {
            res.Headline = $"{primary.RemainingPercent:0.#}%";
            res.HeadlineLabel = "剩余";
            res.Percent = primary.RemainingPercent;
        }
        else if (res.Windows.Count > 0)
        {
            res.Headline = res.Windows[0].ValueText;
            res.HeadlineLabel = res.Windows[0].Label;
        }
        else
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无额度数据"; res.Hint = "Copilot 接口没有返回额度快照";
        }
        return res;
    }

    // ==================== Cursor ====================

    private static string FindCursorToken()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var file in new[]
        {
            Path.Combine(appData, "Cursor", "User", "globalStorage", "storage.json"),
            Path.Combine(appData, "Cursor", "storage.json"),
        })
        {
            try
            {
                if (!File.Exists(file)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    if (p.Name == "cursorAuth/accessToken" && p.Value.ValueKind == JsonValueKind.String)
                    {
                        string v = p.Value.GetString() ?? "";
                        if (v.Length > 8) return v;
                    }
                }
            }
            catch { }
        }
        return "";
    }

    private static async Task<NetworkQuotaResult> FetchCursorAsync(NetworkQuotaResult? cached, CancellationToken ct)
    {
        const string id = "cursor";
        string token = AiQuotaConfig.Get("cursor")?.ApiKey?.Trim() ?? "";
        if (token.Length == 0) token = FindCursorToken();
        if (token.Length == 0)
            return Offline(id, "未登录", "打开 Cursor 登录，或点击此卡片粘贴 Access Token");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api2.cursor.sh/auth/usage");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            req.Headers.TryAddWithoutValidation("User-Agent", "cursor/1.0");
            using var resp = await Http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                return cached != null ? WithCache(cached, DateTime.Now, "登录已过期") : Failed(id, "登录已过期", "打开 Cursor 重新登录账号");
            if (!resp.IsSuccessStatusCode)
                return cached != null ? WithCache(cached, DateTime.Now, $"HTTP {(int)resp.StatusCode}") : Failed(id, "接口错误", $"Cursor 额度接口返回 HTTP {(int)resp.StatusCode}，稍后会自动重试");
            var res = ParseCursorUsage(body);
            res.FetchedAt = DateTime.Now;
            return res;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return cached != null ? WithCache(cached, DateTime.Now, Short(ex.Message)) : Failed(id, "网络不可用", "暂时连不上 Cursor，稍后会自动重试：" + Short(ex.Message));
        }
    }

    public static NetworkQuotaResult ParseCursorUsage(string json)
    {
        var res = new NetworkQuotaResult
        {
            Id = "cursor", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            DetailLine = "Cursor 本月用量",
        };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        DateTime? reset = null;
        string start = Str(root, "startOfMonth");
        if (start.Length > 0 && DateTime.TryParse(start, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var sd))
            reset = sd.ToLocalTime().AddMonths(1);
        double used = -1, limit = -1;
        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in root.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Object) continue;
                double? mx = Num(p.Value, "maxRequestUsage");
                double? nr = Num(p.Value, "numRequests");
                if (mx.HasValue && mx.Value > 0 && nr.HasValue && mx.Value > limit)
                {
                    limit = mx.Value; used = nr.Value;
                }
            }
            if (limit <= 0 && Num(root, "maxRequestUsage") is double rmx && rmx > 0 && Num(root, "numRequests") is double rnr)
            {
                limit = rmx; used = rnr;
            }
        }
        if (limit > 0)
        {
            double remain = Math.Clamp((1 - used / limit) * 100, 0, 100);
            res.Windows.Add(new QuotaWindow
            {
                Label = "本月请求", HasPercent = true, RemainingPercent = remain, UsedPercent = 100 - remain,
                ResetAt = reset, Detail = $"{used:0} / {limit:0} 次",
            });
            res.Headline = $"{remain:0.#}%"; res.HeadlineLabel = "剩余"; res.Percent = remain;
            return res;
        }
        double? planUsed = Num(root, "planPercentUsed") ?? Num(root, "totalPercentUsed");
        if (planUsed.HasValue)
        {
            double remain = Math.Clamp(100 - planUsed.Value, 0, 100);
            res.Windows.Add(new QuotaWindow { Label = "本月额度", HasPercent = true, RemainingPercent = remain, UsedPercent = 100 - remain, ResetAt = reset });
            res.Headline = $"{remain:0.#}%"; res.HeadlineLabel = "剩余"; res.Percent = remain;
            return res;
        }
        res.State = QuotaState.NotConfigured; res.StatusText = "无额度数据"; res.Hint = "Cursor 接口没有返回可识别的额度字段";
        return res;
    }

    // ==================== Kimi / Moonshot ====================

    private static string FirstEnv(params string[] names)
    {
        foreach (var name in names)
        {
            string v = (Environment.GetEnvironmentVariable(name) ?? "").Trim();
            if (v.Length > 0) return v;
        }
        return "";
    }

    private static async Task<NetworkQuotaResult> FetchKimiAsync(NetworkQuotaResult? cached, CancellationToken ct)
    {
        const string id = "kimi";
        string key = AiQuotaConfig.ApiKeyFor("kimi", "MOONSHOT_API_KEY", "KIMI_API_KEY");
        if (key.Length == 0)
            return Offline(id, "未配置", "点击此卡片粘贴 Moonshot API Key 后读取账户余额");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.moonshot.cn/v1/users/me/balance");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var resp = await Http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                return cached != null ? WithCache(cached, DateTime.Now, "Key 无效") : Failed(id, "未授权", "API Key 无效，点击此平台重新填写");
            if (!resp.IsSuccessStatusCode)
                return cached != null ? WithCache(cached, DateTime.Now, $"HTTP {(int)resp.StatusCode}") : Failed(id, "接口错误", $"Moonshot 接口返回 HTTP {(int)resp.StatusCode}，稍后会自动重试");
            var res = ParseKimiBalance(body);
            res.FetchedAt = DateTime.Now;
            return res;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return cached != null ? WithCache(cached, DateTime.Now, Short(ex.Message)) : Failed(id, "网络不可用", "暂时连不上 Moonshot，稍后会自动重试：" + Short(ex.Message));
        }
    }

    public static NetworkQuotaResult ParseKimiBalance(string json)
    {
        var res = new NetworkQuotaResult
        {
            Id = "kimi", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            DetailLine = "Moonshot 开放平台余额",
        };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : root;
        double? available = Num(data, "available_balance");
        if (!available.HasValue)
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无额度数据"; res.Hint = "Moonshot 接口没有返回余额";
            return res;
        }
        string currency = Str(data, "currency");
        string symbol = currency.Contains("USD", StringComparison.OrdinalIgnoreCase) ? "$" : "¥";
        res.Headline = $"{symbol}{available.Value:0.00}";
        res.HeadlineLabel = "余额";
        res.Windows.Add(new QuotaWindow { Label = "账户余额", HasPercent = false, Detail = res.Headline });
        if (Num(data, "cash_balance") is double cash) res.Windows.Add(new QuotaWindow { Label = "现金余额", HasPercent = false, Detail = $"{symbol}{cash:0.00}" });
        if (Num(data, "voucher_balance") is double voucher) res.Windows.Add(new QuotaWindow { Label = "代金券", HasPercent = false, Detail = $"{symbol}{voucher:0.00}" });
        return res;
    }

    // ==================== OpenRouter ====================

    private static async Task<NetworkQuotaResult> FetchOpenRouterAsync(NetworkQuotaResult? cached, CancellationToken ct)
    {
        const string id = "openrouter";
        string key = AiQuotaConfig.ApiKeyFor("openrouter", "OPENROUTER_API_KEY", "OPENROUTER_MANAGEMENT_KEY");
        if (key.Length == 0)
            return Offline(id, "未配置", "点击此卡片粘贴 OpenRouter API Key 后读取额度与余额");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://openrouter.ai/api/v1/credits");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var resp = await Http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                return cached != null ? WithCache(cached, DateTime.Now, "Key 无效") : Failed(id, "未授权", "API Key 无效，点击此平台重新填写");
            if (resp.IsSuccessStatusCode)
            {
                var res = ParseOpenRouterCredits(body);
                res.FetchedAt = DateTime.Now;
                return res;
            }
            // 某些普通 Key 没有 credits 权限，退回 /key 查询限额
            using var kreq = new HttpRequestMessage(HttpMethod.Get, "https://openrouter.ai/api/v1/key");
            kreq.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
            kreq.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var kresp = await Http.SendAsync(kreq, ct);
            string kbody = await kresp.Content.ReadAsStringAsync(ct);
            if (kresp.IsSuccessStatusCode)
            {
                var res = ParseOpenRouterKey(kbody);
                res.FetchedAt = DateTime.Now;
                return res;
            }
            return cached != null ? WithCache(cached, DateTime.Now, $"HTTP {(int)kresp.StatusCode}") : Failed(id, "接口错误", $"OpenRouter 接口返回 HTTP {(int)kresp.StatusCode}，稍后会自动重试");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return cached != null ? WithCache(cached, DateTime.Now, Short(ex.Message)) : Failed(id, "网络不可用", "暂时连不上 OpenRouter，稍后会自动重试：" + Short(ex.Message));
        }
    }

    public static NetworkQuotaResult ParseOpenRouterCredits(string json)
    {
        var res = new NetworkQuotaResult
        {
            Id = "openrouter", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            DetailLine = "OpenRouter 账户额度",
        };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : root;
        double? total = Num(data, "total_credits");
        double? usage = Num(data, "total_usage");
        if (!total.HasValue && !usage.HasValue)
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无额度数据"; res.Hint = "OpenRouter 接口没有返回额度";
            return res;
        }
        double t = total ?? 0, u = usage ?? 0, remain = Math.Max(0, t - u);
        double? pct = t > 0 ? Math.Clamp(remain / t * 100, 0, 100) : null;
        res.Headline = $"${remain:0.00}";
        res.HeadlineLabel = "余额";
        res.Percent = pct;
        res.Windows.Add(new QuotaWindow
        {
            Label = "账户余额", HasPercent = pct.HasValue, RemainingPercent = pct ?? 0, UsedPercent = pct.HasValue ? 100 - pct.Value : 0,
            Detail = $"${remain:0.00} / ${t:0.00}",
        });
        res.Windows.Add(new QuotaWindow { Label = "累计使用", HasPercent = false, Detail = $"${u:0.00}" });
        return res;
    }

    public static NetworkQuotaResult ParseOpenRouterKey(string json)
    {
        var res = new NetworkQuotaResult
        {
            Id = "openrouter", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            DetailLine = "OpenRouter API Key",
        };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : root;
        double? remaining = Num(data, "limit_remaining");
        double? limit = Num(data, "limit");
        double? usage = Num(data, "usage");
        if (remaining.HasValue)
        {
            res.Headline = $"${remaining.Value:0.00}";
            res.HeadlineLabel = "剩余";
            if (limit.HasValue && limit.Value > 0)
            {
                double pct = Math.Clamp(remaining.Value / limit.Value * 100, 0, 100);
                res.Percent = pct;
                res.Windows.Add(new QuotaWindow { Label = "Key 限额", HasPercent = true, RemainingPercent = pct, UsedPercent = 100 - pct, Detail = $"${remaining.Value:0.00} / ${limit.Value:0.00}" });
            }
            else
            {
                res.Windows.Add(new QuotaWindow { Label = "Key 剩余", HasPercent = false, Detail = $"${remaining.Value:0.00}" });
            }
        }
        else if (usage.HasValue)
        {
            res.Headline = $"${usage.Value:0.00}";
            res.HeadlineLabel = "已用";
            res.Windows.Add(new QuotaWindow { Label = "累计使用", HasPercent = false, Detail = $"${usage.Value:0.00}" });
        }
        else
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无额度数据"; res.Hint = "OpenRouter Key 没有设置额度上限";
        }
        return res;
    }

    // ==================== DeepSeek ====================

    private static async Task<NetworkQuotaResult> FetchDeepSeekAsync(NetworkQuotaResult? cached, CancellationToken ct)
    {
        const string id = "deepseek";
        string key = AiQuotaConfig.ApiKeyFor("deepseek", "DEEPSEEK_API_KEY");
        if (key.Length == 0)
            return Offline(id, "未配置", "填写 DeepSeek API Key 后读取官方余额；也可以使用 DeepSeek Harness 读取本机缓存");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.deepseek.com/user/balance");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var resp = await Http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                return cached != null ? WithCache(cached, DateTime.Now, "Key 无效") : Failed(id, "未授权", "DeepSeek API Key 无效，点击此平台重新填写");
            if (!resp.IsSuccessStatusCode)
                return cached != null ? WithCache(cached, DateTime.Now, $"HTTP {(int)resp.StatusCode}") : Failed(id, "接口错误", $"DeepSeek 接口返回 HTTP {(int)resp.StatusCode}，稍后会自动重试");
            var res = ParseDeepSeekBalance(body);
            res.FetchedAt = DateTime.Now;
            return res;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return cached != null ? WithCache(cached, DateTime.Now, Short(ex.Message)) : Failed(id, "网络不可用", "暂时连不上 DeepSeek，稍后会自动重试：" + Short(ex.Message));
        }
    }

    public static NetworkQuotaResult ParseDeepSeekBalance(string json)
    {
        var res = new NetworkQuotaResult
        {
            Id = "deepseek", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            DetailLine = "DeepSeek 官方余额接口",
        };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        JsonElement? picked = null;
        if (root.TryGetProperty("balance_infos", out var infos) && infos.ValueKind == JsonValueKind.Array)
        {
            JsonElement? usd = null;
            foreach (var info in infos.EnumerateArray())
            {
                if (info.ValueKind != JsonValueKind.Object) continue;
                string cur = Str(info, "currency");
                if (cur.Equals("CNY", StringComparison.OrdinalIgnoreCase)) { picked = info; break; }
                if (cur.Equals("USD", StringComparison.OrdinalIgnoreCase)) usd = info;
            }
            picked ??= usd;
        }
        if (!picked.HasValue)
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无余额数据";
            res.Hint = "DeepSeek 接口没有返回 balance_infos";
            return res;
        }
        var infoEl = picked.Value;
        double? total = Num(infoEl, "total_balance");
        if (!total.HasValue)
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无余额数据";
            res.Hint = "DeepSeek 接口没有返回可用余额";
            return res;
        }
        string currency = Str(infoEl, "currency");
        string symbol = currency.Equals("USD", StringComparison.OrdinalIgnoreCase) ? "$" : "¥";
        bool available = !root.TryGetProperty("is_available", out var av) || av.ValueKind != JsonValueKind.False;
        res.Headline = $"{symbol}{total.Value:0.00}";
        res.HeadlineLabel = "余额";
        if (!available)
        {
            res.StatusText = "余额不足";
            res.DetailLine += " · 当前账户已不可调用";
        }
        res.Windows.Add(new QuotaWindow { Label = "账户余额", HasPercent = false, Detail = $"{symbol}{total.Value:0.00}" });
        if (Num(infoEl, "granted_balance") is double granted)
            res.Windows.Add(new QuotaWindow { Label = "赠金余额", HasPercent = false, Detail = $"{symbol}{granted:0.00}" });
        if (Num(infoEl, "topped_up_balance") is double toppedUp)
            res.Windows.Add(new QuotaWindow { Label = "充值余额", HasPercent = false, Detail = $"{symbol}{toppedUp:0.00}" });
        return res;
    }

    // ==================== MiniMax ====================

    private static async Task<NetworkQuotaResult> FetchMinimaxAsync(NetworkQuotaResult? cached, CancellationToken ct)
    {
        const string id = "minimax";
        string key = AiQuotaConfig.ApiKeyFor("minimax", "MINIMAX_API_KEY");
        if (key.Length == 0)
            return Offline(id, "未配置", "点击此卡片粘贴 MiniMax API Key 后查询套餐额度或账户余额");

        string[] roots = { "https://api.minimaxi.com", "https://api.minimax.io" };
        string lastNote = "";
        bool unauthorized = false, networkFailed = false;
        foreach (string root in roots)
        {
            try
            {
                // 1) Token Plan / Coding Plan 额度
                using (var req = new HttpRequestMessage(HttpMethod.Get, root + "/v1/token_plan/remains"))
                {
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
                    req.Headers.TryAddWithoutValidation("Accept", "application/json");
                    using var resp = await Http.SendAsync(req, ct);
                    string body = await resp.Content.ReadAsStringAsync(ct);
                    if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                    {
                        unauthorized = true;
                    }
                    else if (resp.IsSuccessStatusCode)
                    {
                        string statusMsg = ApiStatusMessage(body);
                        if (statusMsg.Length == 0)
                        {
                            var res = ParseMinimaxPlan(body);
                            if (res.State == QuotaState.Ok) { res.FetchedAt = DateTime.Now; return res; }
                            if (res.Hint.Length > 0) lastNote = res.Hint;
                        }
                        else
                        {
                            lastNote = statusMsg;
                            if (IsAuthFailureBody(body)) unauthorized = true;
                        }
                    }
                    else
                    {
                        lastNote = $"HTTP {(int)resp.StatusCode}";
                    }
                }

                // 2) 按量计费 Key：回退查询账户余额
                using (var req2 = new HttpRequestMessage(HttpMethod.Get, root + "/account/query_balance"))
                {
                    req2.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
                    req2.Headers.TryAddWithoutValidation("Accept", "application/json");
                    using var resp2 = await Http.SendAsync(req2, ct);
                    string body2 = await resp2.Content.ReadAsStringAsync(ct);
                    if (resp2.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp2.StatusCode == System.Net.HttpStatusCode.Forbidden)
                    {
                        unauthorized = true;
                    }
                    else if (resp2.IsSuccessStatusCode)
                    {
                        string statusMsg = ApiStatusMessage(body2);
                        if (statusMsg.Length == 0)
                        {
                            var res = ParseMinimaxBalance(body2, root.Contains(".io", StringComparison.OrdinalIgnoreCase) ? "$" : "¥");
                            if (res.State == QuotaState.Ok) { res.FetchedAt = DateTime.Now; return res; }
                            if (res.Hint.Length > 0) lastNote = res.Hint;
                        }
                        else
                        {
                            lastNote = statusMsg;
                            if (IsAuthFailureBody(body2)) unauthorized = true;
                        }
                    }
                    else if (lastNote.Length == 0)
                    {
                        lastNote = $"HTTP {(int)resp2.StatusCode}";
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                networkFailed = true;
                lastNote = Short(ex.Message);
            }
        }
        if (unauthorized)
            return cached != null ? WithCache(cached, DateTime.Now, "Key 无效") : Failed(id, "未授权", "MiniMax API Key 无效，点击此平台重新填写");
        if (cached != null) return WithCache(cached, DateTime.Now, lastNote.Length > 0 ? lastNote : "网络不可用");
        if (networkFailed)
            return Failed(id, "网络不可用", "暂时连不上 MiniMax，稍后会自动重试：" + lastNote);
        return Failed(id, "无额度数据", lastNote.Length > 0 && lastNote != "HTTP 404"
            ? "未能读取 MiniMax 套餐额度或余额：" + lastNote
            : "该 Key 没有返回 MiniMax 套餐额度或账户余额，请确认它属于 Token Plan 或按量计费 API Key");
    }

    public static NetworkQuotaResult ParseMinimaxPlan(string json)
    {
        var res = new NetworkQuotaResult
        {
            Id = "minimax", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            Plan = "Token Plan", DetailLine = "MiniMax Token Plan 官方额度",
        };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("model_remains", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无额度数据";
            res.Hint = ApiStatusMessage(json);
            if (res.Hint.Length == 0) res.Hint = "MiniMax 接口没有返回 model_remains";
            return res;
        }
        JsonElement? picked = null;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string name = Str(item, "model_name");
            if (name.Equals("video", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Length == 0 || name.Equals("general", StringComparison.OrdinalIgnoreCase)) { picked = item; break; }
            picked ??= item;
        }
        if (!picked.HasValue)
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无额度数据"; res.Hint = "MiniMax 接口没有返回可识别的额度条目";
            return res;
        }
        var el = picked.Value;
        double? intervalRemain = PercentFromRemaining(el, "current_interval_remaining_percent", "current_interval_total_count", "current_interval_usage_count");
        double? weeklyRemain = PercentFromRemaining(el, "current_weekly_remaining_percent", "current_weekly_total_count", "current_weekly_usage_count");
        DateTime? intervalReset = TimestampField(el, "end_time");
        DateTime? weeklyReset = TimestampField(el, "weekly_end_time");
        if (intervalRemain.HasValue)
        {
            double remain = Math.Clamp(intervalRemain.Value, 0, 100);
            res.Windows.Add(new QuotaWindow { Label = "5 小时", HasPercent = true, RemainingPercent = remain, UsedPercent = 100 - remain, ResetAt = intervalReset });
        }
        if (weeklyRemain.HasValue)
        {
            double remain = Math.Clamp(weeklyRemain.Value, 0, 100);
            res.Windows.Add(new QuotaWindow { Label = "每周", HasPercent = true, RemainingPercent = remain, UsedPercent = 100 - remain, ResetAt = weeklyReset });
        }
        if (res.Windows.Count == 0)
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无额度数据"; res.Hint = "MiniMax 接口没有返回可识别的剩余百分比";
            return res;
        }
        var primary = res.Windows.FirstOrDefault(w => w.Label == "5 小时") ?? res.Windows[0];
        res.Headline = $"{primary.RemainingPercent:0.#}%";
        res.HeadlineLabel = "剩余";
        res.Percent = primary.RemainingPercent;
        return res;
    }

    public static NetworkQuotaResult ParseMinimaxBalance(string json, string fallbackSymbol = "¥")
    {
        var res = new NetworkQuotaResult
        {
            Id = "minimax", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            DetailLine = "MiniMax 开放平台账户余额",
        };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        double? balance = FindNumber(root, "available_amount") ?? FindNumber(root, "total_balance") ?? FindNumber(root, "balance");
        if (!balance.HasValue)
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无额度数据"; res.Hint = "MiniMax 余额接口没有返回可用余额";
            return res;
        }
        string cur = FindString(root, "currency");
        string symbol = cur.Equals("USD", StringComparison.OrdinalIgnoreCase) ? "$" : (cur.Equals("CNY", StringComparison.OrdinalIgnoreCase) ? "¥" : fallbackSymbol);
        res.Headline = $"{symbol}{balance.Value:0.00}";
        res.HeadlineLabel = "余额";
        res.Windows.Add(new QuotaWindow { Label = "账户余额", HasPercent = false, Detail = $"{symbol}{balance.Value:0.00}" });
        if (FindNumber(root, "cash_balance") is double cash)
            res.Windows.Add(new QuotaWindow { Label = "现金余额", HasPercent = false, Detail = $"{symbol}{cash:0.00}" });
        if (FindNumber(root, "voucher_balance") is double voucher)
            res.Windows.Add(new QuotaWindow { Label = "代金券", HasPercent = false, Detail = $"{symbol}{voucher:0.00}" });
        return res;
    }

    // ==================== 智谱 GLM ====================

    private static async Task<NetworkQuotaResult> FetchZhipuAsync(NetworkQuotaResult? cached, CancellationToken ct)
    {
        const string id = "zhipu";
        string key = AiQuotaConfig.ApiKeyFor("zhipu", "ZHIPU_API_KEY", "ZAI_API_KEY", "BIGMODEL_API_KEY");
        if (key.Length == 0)
            return Offline(id, "未配置", "点击此卡片粘贴智谱 API Key 后查询 GLM Coding Plan 额度");

        string[] bases = { "https://open.bigmodel.cn", "https://api.z.ai" };
        bool unauthorized = false, networkFailed = false;
        string lastNote = "";
        foreach (string baseUrl in bases)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/monitor/usage/quota/limit");
                // 智谱额度接口要求 Authorization 直接放 Key，不能加 Bearer 前缀。
                req.Headers.TryAddWithoutValidation("Authorization", key);
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                using var resp = await Http.SendAsync(req, ct);
                string body = await resp.Content.ReadAsStringAsync(ct);
                if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    unauthorized = true;
                    continue;
                }
                if (!resp.IsSuccessStatusCode)
                {
                    lastNote = $"HTTP {(int)resp.StatusCode}";
                    continue;
                }
                string apiMsg = ApiStatusMessage(body);
                if (apiMsg.Length > 0)
                {
                    lastNote = apiMsg;
                    if (IsAuthFailureBody(body)) unauthorized = true;
                    continue;
                }
                var res = ParseZhipuQuota(body);
                if (res.State == QuotaState.Ok) { res.FetchedAt = DateTime.Now; return res; }
                lastNote = res.Hint;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                networkFailed = true;
                lastNote = Short(ex.Message);
            }
        }
        if (unauthorized)
            return cached != null ? WithCache(cached, DateTime.Now, "Key 无效") : Failed(id, "未授权", "智谱 API Key 无效，点击此平台重新填写");
        if (cached != null) return WithCache(cached, DateTime.Now, lastNote.Length > 0 ? lastNote : "网络不可用");
        if (networkFailed && lastNote.Length == 0)
            return Failed(id, "网络不可用", "暂时连不上智谱额度接口，稍后会自动重试");
        return Failed(id, "无额度数据", lastNote.Length > 0
            ? "未能读取智谱 Coding Plan 额度：" + lastNote
            : "该 Key 没有返回 GLM Coding Plan 额度，请确认已订阅 Coding Plan 且使用的是套餐 API Key");
    }

    public static NetworkQuotaResult ParseZhipuQuota(string json)
    {
        var res = new NetworkQuotaResult
        {
            Id = "zhipu", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            DetailLine = "智谱 GLM Coding Plan 官方额度",
        };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : root;
        string level = Str(data, "level");
        if (level.Length > 0) res.Plan = level.ToUpperInvariant() switch
        {
            "LITE" => "Coding Plan · Lite", "PRO" => "Coding Plan · Pro", "MAX" => "Coding Plan · Max",
            _ => "Coding Plan · " + level,
        };
        if (data.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in limits.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string type = Str(item, "type");
                string label = type.Contains("TIME", StringComparison.OrdinalIgnoreCase) || type.Contains("MCP", StringComparison.OrdinalIgnoreCase)
                    ? (Num(item, "unit") == 5 ? "MCP 月度" : "工具额度")
                    : Num(item, "unit") switch { 3 => "5 小时", 6 => "每周", _ => type.Length > 0 ? type : "额度" };
                double? used = Num(item, "percentage");
                if (!used.HasValue)
                {
                    double? total = Num(item, "usage");
                    double? cur = Num(item, "currentValue");
                    if (total.HasValue && total.Value > 0 && cur.HasValue) used = cur.Value / total.Value * 100;
                }
                if (!used.HasValue && Num(item, "remaining") is double remVal && Num(item, "usage") is double totVal && totVal > 0)
                    used = (totVal - remVal) / totVal * 100;
                if (!used.HasValue && label == "工具额度") continue;
                DateTime? resetAt = TimestampField(item, "nextResetTime");
                double clamped = Math.Clamp(used ?? 0, 0, 100);
                string detail = "";
                if (Num(item, "currentValue") is double cv && Num(item, "usage") is double uv && uv > 0)
                    detail = $"{cv:0.#} / {uv:0.#}";
                else if (Num(item, "remaining") is double rv && Num(item, "usage") is double uv2 && uv2 > 0)
                    detail = $"剩余 {rv:0.#} / {uv2:0.#}";
                res.Windows.Add(new QuotaWindow
                {
                    Label = label, HasPercent = true, RemainingPercent = 100 - clamped, UsedPercent = clamped,
                    ResetAt = resetAt, Detail = detail,
                });
            }
        }
        if (res.Windows.Count == 0)
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无额度数据";
            res.Hint = "该 Key 没有返回 GLM Coding Plan 额度（可能未订阅 Coding Plan，或使用的是普通按量 Key）";
            return res;
        }
        var primary = res.Windows.FirstOrDefault(w => w.Label == "5 小时") ?? res.Windows[0];
        res.Headline = $"{primary.RemainingPercent:0.#}%";
        res.HeadlineLabel = "剩余";
        res.Percent = primary.RemainingPercent;
        return res;
    }

    // ==================== xAI Grok ====================

    private static async Task<NetworkQuotaResult> FetchGrokAsync(NetworkQuotaResult? cached, CancellationToken ct)
    {
        const string id = "grok";
        string key = AiQuotaConfig.ApiKeyFor("grok", "XAI_MANAGEMENT_KEY", "XAI_API_KEY", "GROK_API_KEY");
        if (key.Length == 0)
            return Offline(id, "未配置", "需要 xAI Management Key 与 Team ID 才能查询 Grok 余额");
        string team = AiQuotaConfig.ExtraFor("grok");
        if (team.Length == 0) team = FirstEnv("XAI_TEAM_ID", "GROK_TEAM_ID");
        try
        {
            if (team.Length == 0)
            {
                using var vreq = new HttpRequestMessage(HttpMethod.Get, "https://management-api.x.ai/auth/management-keys/validation");
                vreq.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
                vreq.Headers.TryAddWithoutValidation("Accept", "application/json");
                using var vresp = await Http.SendAsync(vreq, ct);
                string vbody = await vresp.Content.ReadAsStringAsync(ct);
                if (vresp.StatusCode == System.Net.HttpStatusCode.Unauthorized || vresp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                    return cached != null ? WithCache(cached, DateTime.Now, "Management Key 无效") : Failed(id, "未授权", "xAI Management Key 无效，点击此平台重新填写");
                if (vresp.IsSuccessStatusCode)
                {
                    try
                    {
                        using var vdoc = JsonDocument.Parse(vbody);
                        team = Str(vdoc.RootElement, "teamId");
                        if (team.Length == 0) team = Str(vdoc.RootElement, "team_id");
                        if (team.Length == 0 && Str(vdoc.RootElement, "scope").Equals("team", StringComparison.OrdinalIgnoreCase))
                            team = Str(vdoc.RootElement, "scopeId");
                    }
                    catch { }
                }
            }
            if (team.Length == 0)
                return cached != null ? WithCache(cached, DateTime.Now, "缺少 Team ID") : Failed(id, "需要 Team ID", "请填写 xAI Console → Team Settings 里的 Team ID 后再保存");
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://management-api.x.ai/v1/billing/teams/{Uri.EscapeDataString(team)}/prepaid/balance");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var resp = await Http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                return cached != null ? WithCache(cached, DateTime.Now, "未授权") : Failed(id, "未授权", "xAI Management Key 无效或缺少 BillingRead 权限");
            if (!resp.IsSuccessStatusCode)
                return cached != null ? WithCache(cached, DateTime.Now, $"HTTP {(int)resp.StatusCode}") : Failed(id, "接口错误", $"xAI 接口返回 HTTP {(int)resp.StatusCode}，请确认 Team ID 与密钥权限");
            var res = ParseGrokBalance(body);
            res.FetchedAt = DateTime.Now;
            return res;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return cached != null ? WithCache(cached, DateTime.Now, Short(ex.Message)) : Failed(id, "网络不可用", "暂时连不上 xAI Management API（需要能访问 management-api.x.ai 的网络环境）：" + Short(ex.Message));
        }
    }

    public static NetworkQuotaResult ParseGrokBalance(string json)
    {
        var res = new NetworkQuotaResult
        {
            Id = "grok", FetchedAt = DateTime.Now, State = QuotaState.Ok, StatusText = "实时",
            DetailLine = "xAI 预付余额（Management API）",
        };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        double? cents = null;
        if (root.TryGetProperty("total", out var totalEl))
        {
            if (totalEl.ValueKind == JsonValueKind.Object) cents = Num(totalEl, "val");
            else if (totalEl.ValueKind == JsonValueKind.Number && totalEl.TryGetDouble(out double tv)) cents = tv;
        }
        cents ??= FindNumber(root, "val");
        if (!cents.HasValue)
        {
            res.State = QuotaState.NotConfigured; res.StatusText = "无余额数据";
            res.Hint = "xAI 余额接口没有返回 total.val";
            return res;
        }
        // xAI 的 total.val 是带符号的美元分；按官方预付账本示例，-2433 表示余额 $24.33。
        double dollars = -cents.Value / 100.0;
        res.Headline = dollars < 0 ? $"-${Math.Abs(dollars):0.00}" : $"${dollars:0.00}";
        res.HeadlineLabel = "余额";
        res.Windows.Add(new QuotaWindow { Label = "预付余额", HasPercent = false, Detail = res.Headline });
        return res;
    }

    private static DateTime? ParseIso(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto) ? dto.LocalDateTime : null;
    }

    // ==================== 统一平台列表 ====================

    private sealed record NetworkProviderSpec(string Id, string Name, string ShortName, string Badge, string Glyph,
        string AccentHex, string SoftHex, string DefaultHint);

    private static readonly NetworkProviderSpec[] NetworkProviderSpecs =
    {
        new("codex", "Codex", "Codex", "C", "\uE943", "#10A37F", "#E4F6EF", "在 Codex 中登录 ChatGPT 账号后自动读取"),
        new("gemini", "Gemini", "Gemini", "G", "\uE774", "#5B6CFF", "#EEEFFF", "运行 gemini 登录 Google 账号后自动读取"),
        new("claude", "Claude Code", "Claude", "Cl", "\uE8F1", "#D97757", "#FBEDE6", "运行 claude 登录 Anthropic 账号后自动读取"),
        new("copilot", "GitHub Copilot", "Copilot", "CP", "\uE943", "#6E56CF", "#EFECFF", "运行 gh auth login 或在 Copilot 插件中登录后自动读取"),
        new("cursor", "Cursor", "Cursor", "Cu", "\uE8F1", "#111318", "#ECEEF4", "打开 Cursor 并登录账号后自动读取"),
        new("kimi", "Kimi", "Kimi", "K", "\uE774", "#1C1C1E", "#ECECF0", "设置 MOONSHOT_API_KEY 或 KIMI_API_KEY 后自动读取余额"),
        new("openrouter", "OpenRouter", "OpenRouter", "OR", "\uE774", "#0F172A", "#E9EEF7", "设置 OPENROUTER_API_KEY 后自动读取额度与余额"),
        new("qwen", "通义千问", "通义", "Q", "\uE8F1", "#615CED", "#EEECFF", "百炼 API Key 没有公开的余额/额度查询接口，请在阿里云百炼控制台查看用量"),
        new("zhipu", "智谱 GLM", "智谱", "Z", "\uE8F1", "#3B5BFF", "#E9EDFF", "点击此卡片粘贴智谱 API Key 查询 GLM Coding Plan 额度"),
        new("minimax", "MiniMax", "MiniMax", "M", "\uE8F1", "#FF5A4F", "#FFECE9", "点击此卡片粘贴 MiniMax API Key 查询 Token Plan 额度或账户余额"),
        new("grok", "Grok", "Grok", "G", "\uE774", "#111111", "#ECECEC", "需要 xAI Management Key 与 Team ID 才能查询余额"),
        new("windsurf", "Windsurf", "Windsurf", "W", "\uE774", "#0FB5A5", "#E3F8F5", "Windsurf 额度请在客户端内查看"),
        new("trae", "TRAE CN", "TRAE", "T", "\uE8F1", "#FF3D81", "#FFE9F0", "TRAE CN 额度请在客户端内查看"),
        new("qoder", "Qoder", "Qoder", "Qd", "\uE8F1", "#2B4DFF", "#E9EDFF", "Qoder 额度请在客户端内查看"),
        new("codebuddy", "腾讯 CodeBuddy", "CodeBuddy", "CB", "\uE8F1", "#2B7FFF", "#E7F1FF", "腾讯 CodeBuddy 额度请在客户端内查看"),
        new("antigravity", "Antigravity", "Antigravity", "A", "\uE774", "#6C63FF", "#EEECFF", "Antigravity 额度随 Google 账号套餐发放，请在客户端内查看"),
        new("cline", "Cline", "Cline", "Cl", "\uE8F1", "#6C5CE7", "#EEECFF", "Cline 使用自带模型 API Key，余额取决于接入的服务商"),
    };

    private static void ApplyLocalPresence(ProviderQuota q)
    {
        if (q.State != QuotaState.NotConfigured) return;
        bool saved = AiQuotaConfig.IsConfigured(q.Id);
        if (saved)
        {
            q.StatusText = "已配置";
            var extra = AiQuotaConfig.ExtraFor(q.Id);
            bool noteOnly = AiQuotaConfig.Guide(q.Id)?.IsNoteOnly == true;
            q.Hint = noteOnly
                ? (extra.Length > 0 ? $"已记录备注（{extra}），仅用于标记已配置，不会联网检测；实际用量请在客户端或控制台查看；点击可修改" : "已记录备注，仅用于标记已配置，不会联网检测；实际用量请在客户端或控制台查看；点击可修改")
                : (extra.Length > 0 ? $"已配置（{extra}）。实际用量请在对应客户端或控制台查看；点击可修改" : "已配置。实际用量请在对应客户端或控制台查看；点击可修改");
            return;
        }
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        bool installed = false, configured = false;
        switch (q.Id)
        {
            case "qwen":
                configured = FirstEnv("DASHSCOPE_API_KEY", "QWEN_API_KEY").Length > 0;
                installed = Directory.Exists(Path.Combine(profile, ".qwen"));
                break;
            case "zhipu":
                configured = FirstEnv("ZHIPU_API_KEY", "ZAI_API_KEY", "BIGMODEL_API_KEY").Length > 0;
                break;
            case "minimax":
                configured = FirstEnv("MINIMAX_API_KEY").Length > 0;
                break;
            case "grok":
                configured = FirstEnv("XAI_API_KEY", "GROK_API_KEY").Length > 0;
                break;
            case "windsurf":
                installed = Directory.Exists(Path.Combine(appData, "Windsurf")) || Directory.Exists(Path.Combine(profile, ".windsurf"));
                break;
            case "trae":
                installed = Directory.Exists(Path.Combine(appData, "Trae CN")) || Directory.Exists(Path.Combine(appData, "Trae"))
                    || Directory.Exists(Path.Combine(local, "Programs", "Trae CN"));
                break;
            case "qoder":
                installed = Directory.Exists(Path.Combine(appData, "Qoder")) || Directory.Exists(Path.Combine(local, "Programs", "Qoder"));
                break;
            case "codebuddy":
                installed = Directory.Exists(Path.Combine(appData, "CodeBuddy")) || Directory.Exists(Path.Combine(local, "Programs", "CodeBuddy"));
                break;
            case "antigravity":
                installed = Directory.Exists(Path.Combine(local, "Programs", "antigravity")) || Directory.Exists(Path.Combine(local, "Programs", "Antigravity"));
                break;
            case "cline":
                try
                {
                    string ext = Path.Combine(profile, ".vscode", "extensions");
                    installed = Directory.Exists(ext) && Directory.EnumerateDirectories(ext, "saoudrizwan.claude-dev*").Any();
                }
                catch { }
                break;
        }
        if (configured) q.StatusText = "已配置";
        else if (installed) q.StatusText = "已安装";
        else if (q.Id is "windsurf" or "trae" or "qoder" or "antigravity") q.StatusText = "未安装";
        else q.StatusText = "未配置";
        q.Hint += "（点击此平台可配置）";
    }

    private static ProviderQuota BuildNetworkProvider(NetworkProviderSpec spec, List<NetworkQuotaResult> network)
    {
        var q = new ProviderQuota
        {
            Id = spec.Id, Name = spec.Name, ShortName = spec.ShortName, Badge = spec.Badge, Glyph = spec.Glyph,
            AccentHex = spec.AccentHex, SoftHex = spec.SoftHex, State = QuotaState.NotConfigured,
            StatusText = "未登录", Hint = spec.DefaultHint,
        };
        var net = network.FirstOrDefault(n => n.Id == spec.Id);
        if (net != null) CopyNetwork(q, net);
        else ApplyLocalPresence(q);
        return q;
    }

    public static void ApplyToSnapshot(AiUsageSnapshot snap, List<NetworkQuotaResult>? network = null)
    {
        network ??= snap.NetworkQuotas;
        snap.NetworkQuotas = network;
        var now = DateTime.Now;
        var today = now.Date;
        var week = AiUsageMath.WeekStart(now);
        var quotas = new List<ProviderQuota>();

        // ---------- WorkBuddy ----------
        var wb = new ProviderQuota
        {
            Id = "workbuddy", Name = "WorkBuddy", ShortName = "WB", Badge = "W", Glyph = "\uE8F1",
            AccentHex = "#2F6BFF", SoftHex = "#E8F0FF",
        };
        var wbSessions = snap.WorkBuddySessions;
        decimal wbToday = AiUsageMath.WorkBuddySum(wbSessions, today);
        decimal wbWeek = AiUsageMath.WorkBuddySum(wbSessions, week);
        decimal wbAll = AiUsageMath.WorkBuddySum(wbSessions);
        if (snap.WorkBuddyBalanceRemaining.HasValue)
        {
            decimal rem = snap.WorkBuddyBalanceRemaining.Value;
            decimal? total = snap.WorkBuddyBalanceTotal;
            wb.State = QuotaState.Ok;
            wb.StatusText = "本地缓存";
            if (total.HasValue && total.Value > 0)
            {
                double pct = Math.Clamp((double)(rem / total.Value * 100m), 0, 100);
                wb.Percent = pct;
                wb.Headline = $"{pct:0.#}%";
                wb.HeadlineLabel = "剩余";
                wb.Windows.Add(new QuotaWindow { Label = "账户余额", HasPercent = true, RemainingPercent = pct, UsedPercent = 100 - pct,
                    Detail = $"{AiUsageMath.FormatCredit(rem)} / {AiUsageMath.FormatCredit(total.Value)} 额度" });
            }
            else
            {
                wb.Headline = AiUsageMath.FormatCredit(rem);
                wb.HeadlineLabel = "剩余额度";
                wb.Windows.Add(new QuotaWindow { Label = "账户余额", HasPercent = false, Detail = AiUsageMath.FormatCredit(rem) + " 额度" });
            }
            if (snap.WorkBuddyBalanceUpdated.Length > 0) wb.DetailLine = "余额缓存 " + snap.WorkBuddyBalanceUpdated;
        }
        else if (wbSessions.Count > 0)
        {
            wb.State = QuotaState.Ok;
            wb.StatusText = "本地统计";
            wb.Headline = AiUsageMath.FormatCredit(wbToday);
            wb.HeadlineLabel = "今日消耗";
            wb.DetailLine = "WorkBuddy 本地额度记录";
        }
        else
        {
            if (AiQuotaConfig.IsConfigured("workbuddy"))
            {
                wb.State = QuotaState.NotConfigured;
                wb.StatusText = "已配置";
                wb.Hint = "已保存 WorkBuddy 数据目录，等待产生会话数据；点击可修改";
            }
            else
            {
                wb.State = QuotaState.NotConfigured;
                wb.StatusText = "未配置";
                wb.Hint = "点击此平台连接本机 WorkBuddy（" + AiUsageService.WorkBuddyDbPath + "）";
            }
        }
        if (wb.State == QuotaState.Ok)
        {
            wb.Windows.Add(new QuotaWindow { Label = "今日消耗", HasPercent = false, Detail = AiUsageMath.FormatCredit(wbToday) + " 额度" });
            wb.Windows.Add(new QuotaWindow { Label = "本周消耗", HasPercent = false, Detail = AiUsageMath.FormatCredit(wbWeek) + " 额度" });
            wb.Windows.Add(new QuotaWindow { Label = "累计消耗", HasPercent = false, Detail = $"{AiUsageMath.FormatCredit(wbAll)} 额度 · {wbSessions.Count} 个会话" });
            wb.UpdatedAt = now;
        }
        quotas.Add(wb);

        // ---------- DeepSeek（官方余额接口优先，其次 DeepSeek Harness 本地缓存） ----------
        var ds = new ProviderQuota
        {
            Id = "deepseek", Name = "DeepSeek", ShortName = "DS", Badge = "D", Glyph = "\uE774",
            AccentHex = "#4D6BFE", SoftHex = "#EAF0FF",
        };
        var dsToday = AiUsageMath.DeepSeekSum(snap.DeepSeekSessions, today);
        var dsWeek = AiUsageMath.DeepSeekSum(snap.DeepSeekSessions, week);
        var dsAll = AiUsageMath.DeepSeekSum(snap.DeepSeekSessions);
        var dsNet = network.FirstOrDefault(n => n.Id == "deepseek");
        if (dsNet != null && dsNet.State == QuotaState.Error && dsNet.Hint.Length > 0)
            AppLog.Info("AI 额度：DeepSeek 官方余额接口检测失败 - " + dsNet.Hint);
        if (dsNet != null && dsNet.State == QuotaState.Ok)
        {
            CopyNetwork(ds, dsNet);
            if (snap.DeepSeekSessions.Count > 0)
            {
                ds.Windows.Add(new QuotaWindow { Label = "今日用量", HasPercent = false, Detail = $"{AiUsageMath.FormatTokens(dsToday.Total)} tokens（输入 {AiUsageMath.FormatTokens(dsToday.Input)} · 输出 {AiUsageMath.FormatTokens(dsToday.Output)}）" });
                ds.Windows.Add(new QuotaWindow { Label = "本周用量", HasPercent = false, Detail = $"{AiUsageMath.FormatTokens(dsWeek.Total)} tokens" });
                ds.Windows.Add(new QuotaWindow { Label = "累计用量", HasPercent = false, Detail = $"{AiUsageMath.FormatTokens(dsAll.Total)} tokens · 估算 ${dsAll.Cost:0.####}" });
            }
        }
        else if (snap.DeepSeekSessions.Count > 0 || snap.DeepSeekBalanceCny.HasValue)
        {
            ds.State = QuotaState.Ok;
            ds.StatusText = "本地缓存";
            if (snap.DeepSeekBalanceCny.HasValue)
            {
                ds.Headline = $"¥{snap.DeepSeekBalanceCny.Value:0.00}";
                ds.HeadlineLabel = "余额";
                ds.DetailLine = "DeepSeek Harness 本地缓存" + (snap.DeepSeekBalanceAt.HasValue ? $" · {snap.DeepSeekBalanceAt.Value:MM-dd HH:mm}" : "");
                ds.Windows.Add(new QuotaWindow { Label = "账户余额", HasPercent = false, Detail = $"¥{snap.DeepSeekBalanceCny.Value:0.00}" });
            }
            else
            {
                ds.Headline = AiUsageMath.FormatTokens(dsToday.Total);
                ds.HeadlineLabel = "今日 tokens";
                ds.DetailLine = "DeepSeek Harness 本地会话缓存";
            }
            ds.Windows.Add(new QuotaWindow { Label = "今日用量", HasPercent = false, Detail = $"{AiUsageMath.FormatTokens(dsToday.Total)} tokens（输入 {AiUsageMath.FormatTokens(dsToday.Input)} · 输出 {AiUsageMath.FormatTokens(dsToday.Output)}）" });
            ds.Windows.Add(new QuotaWindow { Label = "本周用量", HasPercent = false, Detail = $"{AiUsageMath.FormatTokens(dsWeek.Total)} tokens" });
            ds.Windows.Add(new QuotaWindow { Label = "累计用量", HasPercent = false, Detail = $"{AiUsageMath.FormatTokens(dsAll.Total)} tokens · 估算 ${dsAll.Cost:0.####}" });
            ds.UpdatedAt = now;
            if (dsNet != null && dsNet.Hint.Length > 0) ds.Hint = dsNet.Hint;
        }
        else
        {
            ds.State = QuotaState.NotConfigured;
            if (dsNet != null && dsNet.State == QuotaState.Error)
            {
                ds.State = QuotaState.Error;
                ds.StatusText = dsNet.StatusText;
                ds.Hint = dsNet.Hint;
            }
            else if (AiQuotaConfig.IsConfigured("deepseek"))
            {
                ds.StatusText = "已配置";
                ds.Hint = "已连接本机 DeepSeek Harness（或已保存 API Key），暂未读到余额数据；点击可修改";
            }
            else
            {
                ds.StatusText = "未配置";
                ds.Hint = "点击此平台填写 DeepSeek API Key 查询官方余额，或连接本机 DeepSeek Harness";
            }
        }
        quotas.Add(ds);

        // ---------- 豆包（方舟套餐优先，其次手动记账） ----------
        var doubao = new ProviderQuota
        {
            Id = "doubao", Name = "豆包", ShortName = "豆包", Badge = "豆", Glyph = "\uE8D6",
            AccentHex = "#E0558A", SoftHex = "#FFEAF2",
        };
        var ark = network.FirstOrDefault(n => n.Id == "doubao-ark");
        var entries = snap.DoubaoEntries;
        decimal dbToday = AiUsageMath.DoubaoSum(entries, today);
        decimal dbWeek = AiUsageMath.DoubaoSum(entries, week);
        decimal dbAll = AiUsageMath.DoubaoSum(entries);
        if (ark != null && ark.State == QuotaState.Ok)
        {
            CopyNetwork(doubao, ark);
            doubao.Windows.Insert(0, new QuotaWindow { Label = "手动记账累计", HasPercent = false, Detail = $"{AiUsageMath.FormatCredit(dbAll)} 额度 · {entries.Count} 条" });
        }
        else if (entries.Count > 0)
        {
            doubao.State = QuotaState.Ok;
            doubao.StatusText = "手动记账";
            doubao.Headline = AiUsageMath.FormatCredit(dbAll);
            doubao.HeadlineLabel = "手账累计";
            doubao.DetailLine = "豆包个人额度没有公开接口，这里汇总手动录入";
            doubao.Hint = ark?.Hint ?? "";
            doubao.Windows.Add(new QuotaWindow { Label = "今日消耗", HasPercent = false, Detail = AiUsageMath.FormatCredit(dbToday) + " 额度" });
            doubao.Windows.Add(new QuotaWindow { Label = "本周消耗", HasPercent = false, Detail = AiUsageMath.FormatCredit(dbWeek) + " 额度" });
            doubao.Windows.Add(new QuotaWindow { Label = "累计消耗", HasPercent = false, Detail = $"{AiUsageMath.FormatCredit(dbAll)} 额度 · {entries.Count} 条" });
            doubao.UpdatedAt = now;
        }
        else
        {
            doubao.State = QuotaState.NotConfigured;
            doubao.StatusText = ark?.StatusText == "接口错误" ? ark.StatusText : (AiQuotaConfig.IsConfigured("doubao") ? "已配置" : (ark?.StatusText ?? "未配置"));
            doubao.Hint = ark?.Hint ?? "点击此平台填写方舟 API Key 或登录 arkcli；也可以手动记录任务消耗";
            if (ark != null && ark.State == QuotaState.Error) { doubao.State = QuotaState.Error; doubao.Hint = ark.Hint; }
        }
        quotas.Add(doubao);

        // ---------- 其余平台（已接入实时接口 + 常见 Agent 平台名录） ----------
        foreach (var spec in NetworkProviderSpecs)
            quotas.Add(BuildNetworkProvider(spec, network));

        snap.Quotas = quotas;
    }

    private static void CopyNetwork(ProviderQuota q, NetworkQuotaResult n)
    {
        q.State = n.State;
        q.NetworkLive = true;
        q.IsStaleCache = n.IsStale;
        q.StatusText = n.StatusText;
        q.Headline = n.Headline;
        q.HeadlineLabel = n.HeadlineLabel;
        q.Percent = n.Percent;
        q.Plan = n.Plan;
        q.DetailLine = n.DetailLine;
        q.Hint = n.Hint;
        q.Windows = n.Windows.Select(w => new QuotaWindow
        {
            Label = w.Label, HasPercent = w.HasPercent, RemainingPercent = w.RemainingPercent, UsedPercent = w.UsedPercent,
            ResetAt = w.ResetAt, Detail = w.Detail,
        }).ToList();
        q.UpdatedAt = n.FetchedAt;
    }

    // ==================== 展示过滤 ====================

    /// <summary>任务栏胶囊悬停只列有实时数据或已配置但请求失败的平台，未配置/未登录/未安装的平台不展示。</summary>
    public static List<ProviderQuota> VisibleInTooltip(IEnumerable<ProviderQuota> quotas) =>
        quotas.Where(q => q.IsLive || q.State == QuotaState.Error).ToList();

    /// <summary>额度总览里额外展示的「已配置但暂无实时额度」平台；完全未配置的平台不直接铺在页面上。</summary>
    public static List<ProviderQuota> ConfiguredWithoutLive(IEnumerable<ProviderQuota> quotas) =>
        quotas.Where(q => !q.IsLive && (q.State == QuotaState.Error || AiQuotaConfig.IsConfigured(q.Id))).ToList();

    // ==================== 小工具 ====================

    private static double? PercentFromRemaining(JsonElement obj, string remainKey, string totalKey, string usedKey)
    {
        if (Num(obj, remainKey) is double remain) return remain;
        double? total = Num(obj, totalKey), used = Num(obj, usedKey);
        if (total.HasValue && total.Value > 0 && used.HasValue)
            return (total.Value - used.Value) / total.Value * 100;
        return null;
    }

    private static DateTime? TimestampField(JsonElement obj, string key)
    {
        if (Num(obj, key) is not double v || v <= 0) return null;
        var dt = FromUnix((long)v);
        return dt == DateTime.MinValue ? null : dt;
    }

    public static bool IsAuthFailureBody(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("code", out var c))
                {
                    if (c.ValueKind == JsonValueKind.Number && c.TryGetDouble(out double cn) && (Math.Abs(cn - 401) < 0.01 || Math.Abs(cn - 403) < 0.01)) return true;
                    if (c.ValueKind == JsonValueKind.String)
                    {
                        string cs = c.GetString() ?? "";
                        if (cs == "401" || cs == "403" || cs.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)) return true;
                    }
                }
                if (root.TryGetProperty("base_resp", out var br) && br.ValueKind == JsonValueKind.Object && Num(br, "status_code") is double sc && (Math.Abs(sc - 1004) < 0.01 || Math.Abs(sc - 1008) < 0.01 || Math.Abs(sc - 2049) < 0.01))
                    return true;
            }
            string low = json.ToLowerInvariant();
            return low.Contains("令牌已过期") || low.Contains("验证不正确") || low.Contains("token expired") || low.Contains("login fail") || low.Contains("invalid api key") || low.Contains("invalid api-key") || low.Contains("unauthorized");
        }
        catch { return false; }
    }

    private static string ApiStatusMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return "";
            if (root.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.False)
            {
                string msg = Str(root, "msg");
                return msg.Length > 0 ? msg : Str(root, "message");
            }
            if (root.TryGetProperty("base_resp", out var br) && br.ValueKind == JsonValueKind.Object)
            {
                double? code = Num(br, "status_code");
                if (code.HasValue && Math.Abs(code.Value) > 0.0001)
                {
                    string msg = Str(br, "status_msg");
                    return msg.Length > 0 ? msg : $"status_code={code.Value:0}";
                }
            }
            if (root.TryGetProperty("code", out var c))
            {
                bool bad = false;
                double codeVal = 0;
                if (c.ValueKind == JsonValueKind.Number && c.TryGetDouble(out double cn)) { codeVal = cn; bad = Math.Abs(cn) > 0.0001 && Math.Abs(cn - 200) > 0.0001; }
                else if (c.ValueKind == JsonValueKind.String)
                {
                    string cs = c.GetString() ?? "";
                    if (double.TryParse(cs, NumberStyles.Float, CultureInfo.InvariantCulture, out double cv)) { codeVal = cv; bad = Math.Abs(cv) > 0.0001 && Math.Abs(cv - 200) > 0.0001; }
                    else if (cs.Length > 0) bad = true;
                }
                if (bad)
                {
                    string msg = Str(root, "msg");
                    if (msg.Length == 0) msg = Str(root, "message");
                    return msg.Length > 0 ? msg : $"code={(codeVal != 0 ? codeVal.ToString(CultureInfo.InvariantCulture) : Str(root, "code"))}";
                }
            }
            return "";
        }
        catch { return ""; }
    }

    private static double? FindNumber(JsonElement root, string name, int depth = 0)
    {
        if (depth > 8) return null;
        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in root.EnumerateObject())
            {
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDouble(out double d)) return d;
                    if (p.Value.ValueKind == JsonValueKind.String && double.TryParse(p.Value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ds)) return ds;
                }
            }
            foreach (var p in root.EnumerateObject())
            {
                var hit = FindNumber(p.Value, name, depth + 1);
                if (hit.HasValue) return hit;
            }
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
            {
                var hit = FindNumber(item, name, depth + 1);
                if (hit.HasValue) return hit;
            }
        }
        return null;
    }

    private static string FindString(JsonElement root, string name, int depth = 0)
    {
        if (depth > 8) return "";
        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in root.EnumerateObject())
            {
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                    return p.Value.GetString() ?? "";
            }
            foreach (var p in root.EnumerateObject())
            {
                var hit = FindString(p.Value, name, depth + 1);
                if (hit.Length > 0) return hit;
            }
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
            {
                var hit = FindString(item, name, depth + 1);
                if (hit.Length > 0) return hit;
            }
        }
        return "";
    }

    private static string Str(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var v)) return "";
        if (v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
        if (v.ValueKind == JsonValueKind.Number) return v.GetRawText();
        return "";
    }

    private static double? Num(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d)) return d;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ds)) return ds;
        return null;
    }

    private static DateTime FromUnix(long v)
    {
        try
        {
            if (v <= 0) return DateTime.MinValue;
            return v > 100_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(v).LocalDateTime : DateTimeOffset.FromUnixTimeSeconds(v).LocalDateTime;
        }
        catch { return DateTime.MinValue; }
    }

    private static string Short(string s) => s.Length <= 60 ? s : s[..60] + "…";
}