using System.IO;
using System.Text.Json;

namespace Maxxing.Services;

/// <summary>单个 AI 平台的本机配置。凭据只保存在本机应用数据目录，不上传、不随安装包分发。</summary>
public sealed class ProviderConfig
{
    public string Id { get; set; } = "";
    public string ApiKey { get; set; } = "";
    /// <summary>附加信息：Codex 的 Account ID、WorkBuddy/DeepSeek 的数据目录、或无公开接口平台的账号备注。</summary>
    public string Extra { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTime SavedAt { get; set; } = DateTime.Now;
}

/// <summary>配置对话框使用的平台说明。</summary>
public sealed class ProviderConfigGuide
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>token / apikey / ark / local_data / deepseek / presence</summary>
    public string Kind { get; init; } = "apikey";
    public string KeyLabel { get; init; } = "API Key";
    public string KeyPlaceholder { get; init; } = "粘贴密钥";
    public string ExtraLabel { get; init; } = "";
    public string ExtraPlaceholder { get; init; } = "";
    public string Guide { get; init; } = "";
    public string ConsoleLabel { get; init; } = "";
    public string ConsoleUrl { get; init; } = "";

    public bool ShowKey => Kind is "token" or "apikey" or "ark" or "deepseek";
    public bool ShowExtra => ExtraLabel.Length > 0;
    public bool IsLocalData => Kind is "local_data" or "deepseek";
    /// <summary>只用于记笔记 / 标记已配置，没有可自动检测的公开额度接口。</summary>
    public bool IsNoteOnly => Kind == "presence";
    public bool ExtraRequired => Id == "grok";
}

/// <summary>AI 额度平台的配置存取：%LOCALAPPDATA%\Maxxing\ai-provider-config.json（开发版为 MaxxingDev）。</summary>
public static class AiQuotaConfig
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string ConfigPath => Path.Combine(Storage.DataDir, "ai-provider-config.json");

    private static readonly ProviderConfigGuide[] AllGuides =
    {
        new()
        {
            Id = "workbuddy", Name = "WorkBuddy", Kind = "local_data", ExtraLabel = "工作数据目录",
            ExtraPlaceholder = @"默认 %USERPROFILE%\.workbuddy",
            Guide = "安装并登录 WorkBuddy 后会自动读取本机额度缓存。只有数据放在其他位置时才需要填写：指向包含 workbuddy.db 的目录。",
        },
        new()
        {
            Id = "deepseek", Name = "DeepSeek", Kind = "deepseek",
            KeyLabel = "DeepSeek API Key（可选）", KeyPlaceholder = "粘贴 sk- 开头的 DeepSeek API Key，可留空",
            ExtraLabel = "DeepSeek Harness 数据目录（可选）", ExtraPlaceholder = @"默认 %USERPROFILE%\.dsh",
            Guide = "安装并登录 DeepSeek Harness 后会自动读取本机会话 token 与余额缓存；也可以填写 DeepSeek API Key，保存后直接调用官方余额接口查询账户余额。两项可只填一项。",
            ConsoleLabel = "打开 DeepSeek 开放平台", ConsoleUrl = "https://platform.deepseek.com",
        },
        new()
        {
            Id = "doubao", Name = "豆包", Kind = "ark", KeyLabel = "方舟 API Key",
            KeyPlaceholder = "粘贴火山方舟 Coding Plan 的 ARK_API_KEY",
            Guide = "安装并登录 arkcli 后自动读取；也可以粘贴火山方舟 Coding Plan 的 API Key。未配置时仍可在下方手动记账。",
            ConsoleLabel = "打开火山方舟控制台", ConsoleUrl = "https://console.volcengine.com/ark",
        },
        new()
        {
            Id = "codex", Name = "Codex", Kind = "token", KeyLabel = "Access Token",
            KeyPlaceholder = "粘贴 ~/.codex/auth.json 中的 access_token",
            ExtraLabel = "Account ID（可选）", ExtraPlaceholder = "ChatGPT-Account-Id，可留空",
            Guide = "在 Codex 中登录 ChatGPT 后会自动读取。也可以粘贴 ~/.codex/auth.json 里的 access_token，如有 account_id 一并填入。",
            ConsoleLabel = "打开 ChatGPT", ConsoleUrl = "https://chatgpt.com",
        },
        new()
        {
            Id = "gemini", Name = "Gemini", Kind = "token", KeyLabel = "OAuth Access Token",
            KeyPlaceholder = "粘贴 Gemini CLI 的 access_token",
            Guide = "运行 gemini 登录 Google 账号后自动读取；也可以粘贴 ~/.gemini/oauth_creds.json 里的 access_token。",
            ConsoleLabel = "打开 Google AI Studio", ConsoleUrl = "https://aistudio.google.com",
        },
        new()
        {
            Id = "claude", Name = "Claude Code", Kind = "token", KeyLabel = "OAuth Access Token",
            KeyPlaceholder = "粘贴 Claude Code 的 accessToken",
            Guide = "运行 claude 登录 Anthropic 账号后自动读取；也可以粘贴 ~/.claude/.credentials.json 里的 accessToken。",
            ConsoleLabel = "打开 Claude 控制台", ConsoleUrl = "https://console.anthropic.com",
        },
        new()
        {
            Id = "copilot", Name = "GitHub Copilot", Kind = "token", KeyLabel = "GitHub Token",
            KeyPlaceholder = "粘贴带 Copilot 权限的 GitHub Token",
            Guide = "运行 gh auth login 或在 Copilot 插件登录后自动读取；也可以粘贴带 Copilot 权限的 GitHub Token。",
            ConsoleLabel = "打开 Copilot 设置", ConsoleUrl = "https://github.com/settings/copilot",
        },
        new()
        {
            Id = "cursor", Name = "Cursor", Kind = "token", KeyLabel = "Cursor Access Token",
            KeyPlaceholder = "粘贴 Cursor 的 accessToken",
            Guide = "打开 Cursor 并登录账号后自动读取；也可以粘贴 Cursor storage.json 里的 cursorAuth/accessToken。",
            ConsoleLabel = "打开 Cursor 设置", ConsoleUrl = "https://www.cursor.com/settings",
        },
        new()
        {
            Id = "kimi", Name = "Kimi", Kind = "apikey", KeyLabel = "Moonshot API Key",
            KeyPlaceholder = "粘贴 sk- 开头的 API Key",
            Guide = "到 Moonshot 开放平台创建 API Key，粘贴后即可实时读取账户余额。",
            ConsoleLabel = "打开 Moonshot 开放平台", ConsoleUrl = "https://platform.moonshot.cn/console/api-keys",
        },
        new()
        {
            Id = "openrouter", Name = "OpenRouter", Kind = "apikey", KeyLabel = "OpenRouter API Key",
            KeyPlaceholder = "粘贴 sk-or- 开头的 API Key",
            Guide = "到 OpenRouter 创建 API Key，粘贴后读取账户余额与额度；Key 没有 credits 权限时会自动改用 /key 限额。",
            ConsoleLabel = "打开 OpenRouter Keys", ConsoleUrl = "https://openrouter.ai/keys",
        },
        new()
        {
            Id = "qwen", Name = "通义千问", Kind = "presence",
            ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：已登录百炼账号",
            Guide = "阿里云百炼的 sk- API Key 没有公开的账户余额或个人额度查询接口，填 Key 也无法自动检测。这里只保存账号备注，实际用量请到阿里云百炼控制台查看；这个输入框不会联网校验。",
            ConsoleLabel = "打开阿里云百炼", ConsoleUrl = "https://bailian.console.aliyun.com",
        },
        new()
        {
            Id = "zhipu", Name = "智谱 GLM", Kind = "apikey", KeyLabel = "智谱 API Key",
            KeyPlaceholder = "粘贴智谱开放平台 API Key",
            Guide = "保存后直接调用智谱官方额度接口查询 GLM Coding Plan 的 5 小时与每周额度；国内（open.bigmodel.cn）和国际（api.z.ai）会自动尝试。Key 无效、未订阅 Coding Plan 或接口有变动时会直接显示具体原因。",
            ConsoleLabel = "打开智谱开放平台", ConsoleUrl = "https://open.bigmodel.cn",
        },
        new()
        {
            Id = "minimax", Name = "MiniMax", Kind = "apikey", KeyLabel = "MiniMax API Key",
            KeyPlaceholder = "粘贴 Token Plan 订阅 Key 或按量计费 API Key",
            Guide = "保存后先调用官方 Token Plan 接口查询 5 小时与每周额度；如果填的是按量计费 Key，会自动回退查询账户余额。国内与国际站点会自动尝试，失败时显示具体原因。",
            ConsoleLabel = "打开 MiniMax 开放平台", ConsoleUrl = "https://platform.minimaxi.com",
        },
        new()
        {
            Id = "grok", Name = "Grok", Kind = "apikey", KeyLabel = "xAI Management Key",
            KeyPlaceholder = "粘贴管理密钥（不是普通推理 API Key）",
            ExtraLabel = "Team ID", ExtraPlaceholder = "xAI Console → Team Settings 里的 Team ID",
            Guide = "普通 Grok 推理 API Key 无法查询余额。请在 xAI Console → Settings → Management Keys 创建带 BillingRead 权限的管理密钥，并填写 Team Settings 里的 Team ID；保存后会立即调用官方预付余额接口。",
            ConsoleLabel = "打开 xAI 控制台", ConsoleUrl = "https://console.x.ai",
        },
        new()
        {
            Id = "windsurf", Name = "Windsurf", Kind = "presence",
            ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：已订阅 Pro",
            Guide = "Windsurf 没有公开的个人额度查询接口，这里不会联网检测。下面的备注只用于在本机标记为已配置，实际额度请在客户端内查看。",
            ConsoleLabel = "打开 Windsurf", ConsoleUrl = "https://windsurf.com",
        },
        new()
        {
            Id = "trae", Name = "TRAE CN", Kind = "presence",
            ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：国内版账号",
            Guide = "TRAE CN 没有公开的个人额度查询接口，这里不会联网检测。下面的备注只用于在本机标记为已配置，实际额度请在客户端内查看。",
            ConsoleLabel = "打开 TRAE", ConsoleUrl = "https://www.trae.cn",
        },
        new()
        {
            Id = "qoder", Name = "Qoder", Kind = "presence",
            ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：团队账号",
            Guide = "Qoder 没有公开的个人额度查询接口，这里不会联网检测。下面的备注只用于在本机标记为已配置，实际额度请在客户端内查看。",
            ConsoleLabel = "打开 Qoder", ConsoleUrl = "https://qoder.com",
        },
        new()
        {
            Id = "codebuddy", Name = "腾讯 CodeBuddy", Kind = "presence",
            ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：已登录企业版",
            Guide = "腾讯 CodeBuddy 没有公开的个人额度查询接口，这里不会联网检测。下面的备注只用于在本机标记为已配置，实际额度请在客户端内查看。",
        },
        new()
        {
            Id = "antigravity", Name = "Antigravity", Kind = "presence",
            ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：Google 账号已登录",
            Guide = "Antigravity 额度随 Google 账号套餐发放，没有可直接查询的独立 API Key 接口，这里不会联网检测。下面的备注只用于在本机标记为已配置，实际额度请在客户端内查看。",
            ConsoleLabel = "打开 Antigravity", ConsoleUrl = "https://antigravity.google",
        },
        new()
        {
            Id = "cline", Name = "Cline", Kind = "presence",
            ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：接入的服务商",
            Guide = "Cline 使用自带模型 API Key，余额取决于接入的服务商，没有统一的额度查询接口。下面的备注只用于在本机标记为已配置，实际余额请在对应服务商控制台查看。",
            ConsoleLabel = "打开 Cline", ConsoleUrl = "https://cline.bot",
        },
    };

    public static IReadOnlyList<ProviderConfigGuide> Guides => AllGuides;

    public static ProviderConfigGuide? Guide(string id) => AllGuides.FirstOrDefault(g => g.Id == id);

    // 磁盘格式（v2）：ApiKey / Extra 用 Windows DPAPI（CurrentUser）加密成 Base64，文件里不出现明文密钥。
    private sealed class StoredProvider
    {
        public string Id { get; set; } = "";
        public string KeyEnc { get; set; } = "";
        public string ExtraEnc { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public DateTime SavedAt { get; set; }
    }

    private sealed class StoreEnvelope
    {
        public int Format { get; set; } = 2;
        public Dictionary<string, StoredProvider> Providers { get; set; } = new();
    }

    private sealed class PortableProvider
    {
        public string Id { get; set; } = "";
        public string ApiKey { get; set; } = "";
        public string Extra { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public DateTime SavedAt { get; set; }
    }

    private sealed class PortableEnvelope
    {
        public string Format { get; set; } = "portable-1";
        public Dictionary<string, PortableProvider> Providers { get; set; } = new();
    }

    private static string PathAt(string dataDir) => Path.Combine(dataDir, "ai-provider-config.json");

    private static Dictionary<string, ProviderConfig> ReadAllAt(string dataDir)
    {
        var map = new Dictionary<string, ProviderConfig>(StringComparer.OrdinalIgnoreCase);
        string path = PathAt(dataDir);
        if (!File.Exists(path)) return map;
        try
        {
            string json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            int version = 0;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("format", out var fmt) && fmt.TryGetInt32(out version) && version >= 2
                && root.TryGetProperty("providers", out _))
            {
                var env = JsonSerializer.Deserialize<StoreEnvelope>(json, Opt);
                if (env?.Providers != null)
                {
                    foreach (var kv in env.Providers)
                    {
                        var sp = kv.Value;
                        if (sp == null) continue;
                        string id = string.IsNullOrWhiteSpace(sp.Id) ? kv.Key : sp.Id;
                        var cfg = new ProviderConfig
                        {
                            Id = id,
                            ApiKey = Dpapi.Unprotect(sp.KeyEnc),
                            Extra = Dpapi.Unprotect(sp.ExtraEnc),
                            Enabled = sp.Enabled,
                            SavedAt = sp.SavedAt,
                        };
                        if (sp.KeyEnc.Length > 0 && cfg.ApiKey.Length == 0) AppLog.Warn($"AI 平台凭据解密失败（可能来自其他 Windows 账号或已损坏）：{id}");
                        map[id] = cfg;
                    }
                }
                return map;
            }

            // 旧版明文格式：读入后立刻迁移成 DPAPI 加密格式
            var legacy = JsonSerializer.Deserialize<Dictionary<string, ProviderConfig>>(json, Opt);
            if (legacy != null)
            {
                foreach (var kv in legacy)
                {
                    var c = kv.Value ?? new ProviderConfig();
                    if (string.IsNullOrWhiteSpace(c.Id)) c.Id = kv.Key;
                    map[c.Id] = c;
                }
                try
                {
                    WriteAllAt(dataDir, map);
                    AppLog.Info("已把旧版明文 AI 平台配置迁移为 Windows DPAPI 加密存储。");
                }
                catch (Exception ex) { AppLog.Warn("迁移 AI 平台凭据为加密格式失败：" + ex.Message); }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("读取 AI 平台配置失败：" + ex.Message);
        }
        return map;
    }

    private static void WriteAllAt(string dataDir, Dictionary<string, ProviderConfig> all)
    {
        var env = new StoreEnvelope { Format = 2 };
        foreach (var kv in all)
        {
            var cfg = kv.Value;
            if (cfg == null) continue;
            string id = string.IsNullOrWhiteSpace(cfg.Id) ? kv.Key : cfg.Id;
            env.Providers[id] = new StoredProvider
            {
                Id = id,
                KeyEnc = Dpapi.Protect(cfg.ApiKey),
                ExtraEnc = Dpapi.Protect(cfg.Extra),
                Enabled = cfg.Enabled,
                SavedAt = cfg.SavedAt,
            };
        }
        Directory.CreateDirectory(dataDir);
        AtomicFile.WriteAllText(PathAt(dataDir), JsonSerializer.Serialize(env, Opt));
    }

    private static Dictionary<string, ProviderConfig> ReadAll() => ReadAllAt(Storage.DataDir);
    private static void WriteAll(Dictionary<string, ProviderConfig> all) => WriteAllAt(Storage.DataDir, all);

    /// <summary>导出便携格式（明文 JSON 字节），仅供备份流程在内存里用备份口令加密后写入 zip。</summary>
    public static byte[] ExportPortableBytes(string? dataDir = null)
    {
        dataDir ??= Storage.DataDir;
        Dictionary<string, ProviderConfig> all;
        lock (Gate) all = ReadAllAt(dataDir);
        var env = new PortableEnvelope { Format = "portable-1" };
        foreach (var kv in all)
        {
            var c = kv.Value;
            if (c == null) continue;
            env.Providers[kv.Key] = new PortableProvider
            {
                Id = c.Id, ApiKey = c.ApiKey ?? "", Extra = c.Extra ?? "", Enabled = c.Enabled, SavedAt = c.SavedAt,
            };
        }
        return System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(env, Opt));
    }

    /// <summary>把备份里用口令解出来的便携格式写成本机 DPAPI 加密配置。</summary>
    public static bool ImportPortableBytes(byte[] bytes, string? dataDir = null)
    {
        dataDir ??= Storage.DataDir;
        try
        {
            var env = JsonSerializer.Deserialize<PortableEnvelope>(bytes, Opt);
            if (env == null || env.Format != "portable-1") return false;
            var map = new Dictionary<string, ProviderConfig>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in env.Providers)
            {
                var p = kv.Value;
                if (p == null) continue;
                string id = string.IsNullOrWhiteSpace(p.Id) ? kv.Key : p.Id;
                map[id] = new ProviderConfig { Id = id, ApiKey = p.ApiKey ?? "", Extra = p.Extra ?? "", Enabled = p.Enabled, SavedAt = p.SavedAt };
            }
            WriteAllAt(dataDir, map);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("恢复 AI 凭据失败：" + ex.Message);
            return false;
        }
    }

    public static Dictionary<string, ProviderConfig> LoadAll()
    {
        lock (Gate) return ReadAll();
    }

    public static ProviderConfig? Get(string id)
    {
        lock (Gate) return ReadAll().TryGetValue(id, out var c) ? c : null;
    }

    public static void Save(ProviderConfig cfg)
    {
        if (string.IsNullOrWhiteSpace(cfg.Id)) return;
        lock (Gate)
        {
            var all = ReadAll();
            cfg.Id = cfg.Id.Trim().ToLowerInvariant();
            cfg.ApiKey = (cfg.ApiKey ?? "").Trim();
            cfg.Extra = (cfg.Extra ?? "").Trim();
            cfg.Enabled = true;
            cfg.SavedAt = DateTime.Now;
            all[cfg.Id] = cfg;
            WriteAll(all);
        }
    }

    public static void Remove(string id)
    {
        lock (Gate)
        {
            var all = ReadAll();
            if (all.Remove(id)) WriteAll(all);
        }
    }

    public static bool IsConfigured(string id)
    {
        var c = Get(id);
        return c != null && c.Enabled;
    }

    /// <summary>优先取用户在本机保存的 Key，没有时再读环境变量。</summary>
    public static string ApiKeyFor(string id, params string[] envNames)
    {
        var c = Get(id);
        if (c != null && c.Enabled && !string.IsNullOrWhiteSpace(c.ApiKey)) return c.ApiKey.Trim();
        foreach (var name in envNames)
        {
            string v = (Environment.GetEnvironmentVariable(name) ?? "").Trim();
            if (v.Length > 0) return v;
        }
        return "";
    }

    public static string ExtraFor(string id)
    {
        var c = Get(id);
        return c != null && c.Enabled ? (c.Extra ?? "").Trim() : "";
    }
}