using System.IO;
using System.Text.Json;

namespace ClearLens.Services;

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
    /// <summary>token / apikey / ark / local_data / presence</summary>
    public string Kind { get; init; } = "apikey";
    public string KeyLabel { get; init; } = "API Key";
    public string KeyPlaceholder { get; init; } = "粘贴密钥";
    public string ExtraLabel { get; init; } = "";
    public string ExtraPlaceholder { get; init; } = "";
    public string Guide { get; init; } = "";
    public string ConsoleLabel { get; init; } = "";
    public string ConsoleUrl { get; init; } = "";

    public bool ShowKey => Kind is "token" or "apikey" or "ark" or "presence";
    public bool ShowExtra => ExtraLabel.Length > 0;
    public bool IsLocalData => Kind == "local_data";
}

/// <summary>AI 额度平台的配置存取：%LOCALAPPDATA%\Maxxing\ai-provider-config.json（开发版为 MaxxingDev）。</summary>
public static class AiQuotaConfig
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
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
            Id = "deepseek", Name = "DeepSeek Harness", Kind = "local_data", ExtraLabel = "数据目录（.dsh）",
            ExtraPlaceholder = @"默认 %USERPROFILE%\.dsh",
            Guide = "使用 DeepSeek Harness 后会自动读取本机会话 token 与余额缓存。数据放在其他位置时，填写 .dsh 目录。",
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
            Id = "qwen", Name = "通义千问", Kind = "apikey", KeyLabel = "百炼 API Key（可选）",
            KeyPlaceholder = "粘贴 DashScope API Key",
            Guide = "通义千问个人额度暂无公开接口。配置 API Key 后会标记为已配置，实际用量请到阿里云百炼控制台查看。",
            ConsoleLabel = "打开阿里云百炼", ConsoleUrl = "https://bailian.console.aliyun.com",
        },
        new()
        {
            Id = "zhipu", Name = "智谱 GLM", Kind = "apikey", KeyLabel = "智谱 API Key（可选）",
            KeyPlaceholder = "粘贴智谱开放平台 API Key",
            Guide = "智谱 GLM 个人额度暂无公开接口。配置后会标记为已配置，实际用量请在开放平台编码套餐页查看。",
            ConsoleLabel = "打开智谱开放平台", ConsoleUrl = "https://open.bigmodel.cn",
        },
        new()
        {
            Id = "minimax", Name = "MiniMax", Kind = "apikey", KeyLabel = "MiniMax API Key（可选）",
            KeyPlaceholder = "粘贴 MiniMax 开放平台 API Key",
            Guide = "MiniMax 个人额度暂无公开接口。配置后会标记为已配置，实际用量请在开放平台控制台查看。",
            ConsoleLabel = "打开 MiniMax 开放平台", ConsoleUrl = "https://platform.minimaxi.com",
        },
        new()
        {
            Id = "grok", Name = "Grok", Kind = "apikey", KeyLabel = "xAI API Key（可选）",
            KeyPlaceholder = "粘贴 xAI API Key",
            Guide = "Grok 个人额度暂无公开接口。配置后会标记为已配置，实际用量请在 xAI 控制台查看。",
            ConsoleLabel = "打开 xAI 控制台", ConsoleUrl = "https://console.x.ai",
        },
        new()
        {
            Id = "windsurf", Name = "Windsurf", Kind = "presence", KeyLabel = "API Key（可选）",
            KeyPlaceholder = "可留空", ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：已订阅 Pro",
            Guide = "Windsurf 额度请在客户端内查看。可填写账号备注或 API Key，把它标记为已配置。",
            ConsoleLabel = "打开 Windsurf", ConsoleUrl = "https://windsurf.com",
        },
        new()
        {
            Id = "trae", Name = "TRAE CN", Kind = "presence", KeyLabel = "API Key（可选）",
            KeyPlaceholder = "可留空", ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：国内版账号",
            Guide = "TRAE CN 额度请在客户端内查看。可填写账号备注或 API Key，把它标记为已配置。",
            ConsoleLabel = "打开 TRAE", ConsoleUrl = "https://www.trae.cn",
        },
        new()
        {
            Id = "qoder", Name = "Qoder", Kind = "presence", KeyLabel = "API Key（可选）",
            KeyPlaceholder = "可留空", ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：团队账号",
            Guide = "Qoder 额度请在客户端内查看。可填写账号备注或 API Key，把它标记为已配置。",
            ConsoleLabel = "打开 Qoder", ConsoleUrl = "https://qoder.com",
        },
        new()
        {
            Id = "codebuddy", Name = "腾讯 CodeBuddy", Kind = "presence", KeyLabel = "API Key（可选）",
            KeyPlaceholder = "可留空", ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：已登录企业版",
            Guide = "腾讯 CodeBuddy 额度请在客户端内查看。可填写账号备注或 API Key，把它标记为已配置。",
        },
        new()
        {
            Id = "antigravity", Name = "Antigravity", Kind = "presence", KeyLabel = "API Key（可选）",
            KeyPlaceholder = "可留空", ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：Google 账号已登录",
            Guide = "Antigravity 额度随 Google 账号套餐发放，请在客户端内查看。可填写备注，把它标记为已配置。",
            ConsoleLabel = "打开 Antigravity", ConsoleUrl = "https://antigravity.google",
        },
        new()
        {
            Id = "cline", Name = "Cline", Kind = "presence", KeyLabel = "API Key（可选）",
            KeyPlaceholder = "可留空", ExtraLabel = "账号 / 备注", ExtraPlaceholder = "例如：接入的服务商",
            Guide = "Cline 使用自带模型 API Key，余额取决于接入的服务商。可填写备注或 API Key，把它标记为已配置。",
            ConsoleLabel = "打开 Cline", ConsoleUrl = "https://cline.bot",
        },
    };

    public static IReadOnlyList<ProviderConfigGuide> Guides => AllGuides;

    public static ProviderConfigGuide? Guide(string id) => AllGuides.FirstOrDefault(g => g.Id == id);

    private static Dictionary<string, ProviderConfig> ReadAll()
    {
        try
        {
            if (File.Exists(ConfigPath))
                return JsonSerializer.Deserialize<Dictionary<string, ProviderConfig>>(File.ReadAllText(ConfigPath))
                       ?? new Dictionary<string, ProviderConfig>(StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        return new Dictionary<string, ProviderConfig>(StringComparer.OrdinalIgnoreCase);
    }

    private static void WriteAll(Dictionary<string, ProviderConfig> all)
    {
        Directory.CreateDirectory(Storage.DataDir);
        AtomicFile.WriteAllText(ConfigPath, JsonSerializer.Serialize(all, Opt));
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