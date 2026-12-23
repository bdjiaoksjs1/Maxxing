namespace Maxxing.Models;

/// <summary>免费模型一行：模型名、消耗倍率 / 价格、备注。</summary>
public sealed class AiFreeModelRow
{
    public string Name { get; init; } = "";
    public string Rate { get; init; } = "";
    public string Note { get; init; } = "";
}

/// <summary>付费档一行：档位名、价格、每月额度、备注。</summary>
public sealed class AiPaidPlanRow
{
    public string Name { get; init; } = "";
    public string Price { get; init; } = "";
    public string Quota { get; init; } = "";
    public string Note { get; init; } = "";
}

/// <summary>一家国内 AI Agent / 大模型平台的免费额度档案。</summary>
public sealed class AiFreeTierPlatform
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Vendor { get; init; } = "";
    /// <summary>编程 Agent / API 平台 / 通用助手</summary>
    public string Category { get; init; } = "";
    public string LogoId { get; init; } = "";
    public string Accent { get; init; } = "#3D6FE8";
    public string Tagline { get; init; } = "";

    // 免费账本
    public string Daily { get; init; } = "";
    public string Monthly { get; init; } = "";
    public string Expiry { get; init; } = "";
    public string SignIn { get; init; } = "";
    public string NewGift { get; init; } = "";
    public string FreeModelsSummary { get; init; } = "";
    public IReadOnlyList<AiFreeModelRow> FreeModels { get; init; } = Array.Empty<AiFreeModelRow>();

    // 付费版（小块）
    public string PaidSummary { get; init; } = "";
    public IReadOnlyList<AiPaidPlanRow> PaidPlans { get; init; } = Array.Empty<AiPaidPlanRow>();

    // 估值与评分
    public string MonthlyValueText { get; init; } = "—";
    public string ValueBasis { get; init; } = "";
    public double ValueScore { get; init; }
    public double ContinuityScore { get; init; }
    public double ModelScore { get; init; }
    public double EaseScore { get; init; }

    public string Verdict { get; init; } = "";
    public string Caveat { get; init; } = "";
    public string SourceName { get; init; } = "";
    public string SourceUrl { get; init; } = "";

    public double Score => Math.Round(ValueScore + ContinuityScore + ModelScore + EaseScore, 1);
    public string ScoreText => Score.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    public string Grade => Score >= 70 ? "S" : Score >= 55 ? "A" : Score >= 40 ? "B" : "C";
    public string GradeLabel => Grade switch
    {
        "S" => "闭眼薅",
        "A" => "值得薅",
        "B" => "顺手薅",
        _ => "别指望",
    };
}

/// <summary>
/// 「国内 AI Agent · 可白嫖度榜」的静态数据。口径：各平台官网 / 官方文档公开的免费额度，
/// 核对日期见 UpdatedAt。月白嫖价值按官方定价或套餐价折算，仅用于横向比较，不代表官方承诺。
/// </summary>
public static class AiFreeTierCatalog
{
    public const string UpdatedAt = "2026-12-22";
    public const string FormulaNote = "白嫖指数 = 月白嫖价值（45）+ 持续性（25）+ 免费模型成色（20）+ 领取门槛（10）";

    public static readonly IReadOnlyList<AiFreeTierPlatform> Platforms = new List<AiFreeTierPlatform>
    {
        new()
        {
            Id = "xfyun", Name = "讯飞星辰 MaaS", Vendor = "科大讯飞", Category = "API 平台",
            LogoId = "xfyun", Accent = "#1E6FFF", Tagline = "新号白拿 10 亿 tokens，一个月内随便跑",
            Daily = "无每日额度，一次性领取",
            Monthly = "新用户 Spark-X2.6 10 亿 tokens（一次性）",
            Expiry = "领取起 31 天，到期清零",
            SignIn = "无签到",
            NewGift = "Spark-X2.6 专属 10 亿 tokens（每人限 1 次）",
            FreeModelsSummary = "Spark-X2.6（10 亿包内免费）；4B / 1.7B 小模型长期免费",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "Spark-X2.6", Rate = "10 亿 tokens 免费包", Note = "超出按量：输入 ¥0.9 / 输出 ¥3.6 每百万（6 折）" },
                new() { Name = "Spark-X2.6-4B", Rate = "限时免费", Note = "轻量任务、分类打标" },
                new() { Name = "Spark-X2.5-1.7B", Rate = "免费", Note = "超轻量场景" },
            },
            PaidSummary = "按量计费：旗舰 Spark-X2.6 输入 ¥0.9 / 输出 ¥3.6 每百万 tokens（6 折），缓存命中 ¥0.08；预存卡低至 4.2 折。平台另上架 GLM-5.4、Kimi-K3.1-Pro、DeepSeek-V4.1-Flash、MiniMax-M4 等按量模型。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "Spark-X2.6 按量", Price = "输入 ¥0.9 / 百万\n输出 ¥3.6 / 百万", Quota = "无月包", Note = "6 折活动价；缓存 ¥0.08 / 百万" },
                new() { Name = "预存卡", Price = "低至 4.2 折", Quota = "充值预存", Note = "适合长期跑量" },
            },
            MonthlyValueText = "≈ ¥900", ValueBasis = "10 亿 tokens × 输入价 ¥0.9/百万",
            ValueScore = 45.0, ContinuityScore = 9, ModelScore = 17, EaseScore = 8,
            Verdict = "额度最大的一次性羊毛，一个号 10 亿 tokens，够跑几百万字。",
            Caveat = "只限 Spark-X2.6；领取弹窗默认勾选「额度用尽自动转按量计费」，一定手动取消；活动到 12-31，额度领取后 31 天到期。",
            SourceName = "讯飞星辰 MaaS 官网 / 年终钜惠活动页", SourceUrl = "https://www.xfyun.cn/activities/promotion",
        },
        new()
        {
            Id = "qiniu", Name = "七牛云 Conatus", Vendor = "七牛云", Category = "API 平台",
            LogoId = "qiniu", Accent = "#0A6CFF", Tagline = "实名后每天白嫖 1 亿 tokens，量大到夸张",
            Daily = "每日 1 亿 tokens（实名认证后自动到账；单笔充值 >100 元升到 10 亿/天）",
            Monthly = "约 30 亿 tokens/月",
            Expiry = "每日 00:00 重置，不结转，缓存输入也计入",
            SignIn = "无签到，实名即享",
            NewGift = "无额外新户礼，实名认证后每日额度自动生效",
            FreeModelsSummary = "qiniu/conatus-free（1M 上下文融合模型，128K 输出）+ nemotron-3-ultra-550b-a55b-free",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "qiniu/conatus-free", Rate = "免费（计入每日额度）", Note = "1M 上下文，128K 输出；兼容 OpenAI / Anthropic 协议" },
                new() { Name = "nvidia/nemotron-3-ultra-550b-a55b-free", Rate = "免费", Note = "需实名认证" },
            },
            PaidSummary = "本期不提供按量付费，额度用完直接拒绝请求；活动结束后转正式计费（以官网为准）。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "实名免费档", Price = "¥0", Quota = "1 亿 tokens/天", Note = "每日 0 点重置" },
                new() { Name = "充值加速", Price = "任意一笔 >100 元到账", Quota = "10 亿 tokens/天", Note = "只是提额，不抵额度" },
            },
            MonthlyValueText = "≈ ¥3,000", ValueBasis = "30 亿 tokens × 保守 ¥1/百万（免费融合模型无公开单价）",
            ValueScore = 45.0, ContinuityScore = 8, ModelScore = 17, EaseScore = 8,
            Verdict = "当下单日额度最高的免费模型，跑长文档、批量任务首选。",
            Caveat = "活动到 2026-12-31 23:59；未实名额度为 0；额度用完直接拒答，不会自动转计费。",
            SourceName = "七牛云 Conatus 免费模型活动页", SourceUrl = "https://www.qiniu.com/ai/free-models/conatus-2026",
        },
        new()
        {
            Id = "doubao", Name = "火山方舟", Vendor = "字节跳动", Category = "API 平台",
            LogoId = "doubao", Accent = "#3D6FE8", Tagline = "模型最全的免费池：新户每模型 50 万 + 每日 500 万返还",
            Daily = "协作奖励计划：每日每模型最多 500 万 tokens 返还（次日到账，30 天有效）",
            Monthly = "新户一次性每模型 50 万 tokens（累计 2500 万+）；协作奖励约 1.5 亿/月（仅 Doubao-Seed-Evolving）",
            Expiry = "新户包按活动规则；每日返还包 30 天有效",
            SignIn = "无签到，改为「授权数据换额度」",
            NewGift = "每模型 50 万 tokens（一次性，主账号共享）",
            FreeModelsSummary = "Doubao-Seed-2.1-pro / lite、Seed-2.0-mini、Seed-Evolving；平台还聚合 Kimi-K3.1-Pro、GLM-5.4、DeepSeek-V4.1、MiniMax 等",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "Doubao-Seed-2.1-pro", Rate = "AFP 2.5", Note = "旗舰" },
                new() { Name = "Doubao-Seed-2.1-lite", Rate = "AFP 0.5", Note = "日常主力" },
                new() { Name = "Doubao-Seed-2.0-mini", Rate = "AFP 0.25", Note = "最便宜" },
                new() { Name = "Doubao-Seed-Evolving", Rate = "AFP 2.5", Note = "唯一在协作奖励计划内，每日 500 万返还" },
                new() { Name = "DeepSeek-V4.1-Flash", Rate = "AFP 0.75 / 1", Note = "1214 版 0.75，Economy 版 1" },
                new() { Name = "GLM-5.3-Flash", Rate = "AFP 0.5", Note = "第三方模型同样可用" },
            },
            PaidSummary = "Coding Plan Lite ¥40 / Pro ¥200；Agent Plan Small–Max ¥40–¥1000 按 AFP 计；首两月 Small ¥9.9 / Medium ¥49.9（至 2027-03-31）。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "Coding Plan Lite", Price = "¥40/月", Quota = "1200/5h · 9000/周 · 18000/月", Note = "请求数计" },
                new() { Name = "Coding Plan Pro", Price = "¥200/月", Quota = "Lite × 5", Note = "重度使用" },
                new() { Name = "Agent Plan Small", Price = "¥40/月（首两月 ¥9.9）", Quota = "2000/5h · 7000/周 · 20000 AFP/月", Note = "Doubao + 第三方模型" },
                new() { Name = "Agent Plan Medium", Price = "¥200/月（首两月 ¥49.9）", Quota = "10000/35000/100000 AFP", Note = "—" },
                new() { Name = "Agent Plan Large / Max", Price = "¥500 / ¥1000", Quota = "25000–50000 / 87500–175000 / 250000–500000 AFP", Note = "重量级" },
            },
            MonthlyValueText = "≈ ¥75", ValueBasis = "协作奖励 1.5 亿 tokens/月 × Seed-Evolving 的 AFP 折算",
            ValueScore = 31.8, ContinuityScore = 20, ModelScore = 19, EaseScore = 7,
            Verdict = "想用旗舰又想白嫖，靠「每日返还」长期续杯，模型池也最全。",
            Caveat = "协作奖励需把推理数据授权给火山（授权期永久，可撤回但已采集部分不可撤回），目前仅 Doubao-Seed-Evolving 在册。",
            SourceName = "火山方舟《协作奖励计划》官方文档", SourceUrl = "https://www.volcengine.com/docs/82379/collaboration-reward-program",
        },
        new()
        {
            Id = "unisound", Name = "云知声 U Plan", Vendor = "云知声", Category = "API 平台",
            LogoId = "unisound", Accent = "#2B7DE9", Tagline = "每周都发 2500 积分，细水长流型",
            Daily = "5 小时窗口 500 积分",
            Monthly = "每周 2,500 积分（约 1 万+ / 月），U2-Flash 约 2.64 亿 tokens/月",
            Expiry = "积分不累积，窗口结束清零",
            SignIn = "无签到，Free 档需手动点「立即领取」",
            NewGift = "附赠 U2-ASR 8 小时、U2-TTS 4 万字、U2-OCR 737.5 万 tokens 等",
            FreeModelsSummary = "U2-Flash（输入系数 1 / 缓存 0.2 / 输出 2）、U2-Med，以及语音、OCR 全家桶",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "U2-Flash", Rate = "窗口 500 积分", Note = "月约 2.64 亿 tokens" },
                new() { Name = "U2-Med", Rate = "积分同池", Note = "医疗垂类" },
                new() { Name = "U2-ASR", Rate = "赠 8 小时", Note = "语音识别" },
                new() { Name = "U2-TTS", Rate = "赠 4 万字", Note = "语音合成" },
                new() { Name = "U2-OCR / U2-OCR-Med", Rate = "各 737.5 万 tokens", Note = "OCR" },
            },
            PaidSummary = "Standard ¥59/月（首月 ¥29.5）：每周 10,000 积分，月约 10.57 亿 tokens；Plus ¥269/月：每周 60,000 积分，月约 63.35 亿 tokens。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "Standard", Price = "¥59/月（首月 ¥29.5）", Quota = "每周 10,000 积分", Note = "约 10.57 亿 tokens/月" },
                new() { Name = "Plus", Price = "¥269/月", Quota = "每周 60,000 积分", Note = "约 63.35 亿 tokens/月" },
            },
            MonthlyValueText = "≈ ¥64", ValueBasis = "每周 2500 积分 × 4.33 周，按 Standard 档折算",
            ValueScore = 30.3, ContinuityScore = 24, ModelScore = 13, EaseScore = 9,
            Verdict = "每周循环、长期有效，最稳的「每周领工资」。",
            Caveat = "Free 不会自动发，要手动点领取；套餐 Key 与按量 Key 不互通；积分窗口结束清零。",
            SourceName = "云知声 MaaS Token Plan 官网", SourceUrl = "https://maas.unisound.com/token-plan",
        },
        new()
        {
            Id = "trae", Name = "TRAE CN", Vendor = "字节跳动", Category = "编程 Agent",
            LogoId = "trae", Accent = "#FF3D81", Tagline = "每天签到 50 + 每月登录 500，零门槛",
            Daily = "每日签到 50 积分（31 天有效）",
            Monthly = "每月登录 500 积分（当月有效）+ 签到约 1500 积分 ≈ 2000 积分/月",
            Expiry = "积分到期不结转；月登录积分仅当月有效",
            SignIn = "签到一个月约 1500 积分",
            NewGift = "新用户注册一次性 1,000 积分（31 天）；邀请各 500（单人封顶 3,500）",
            FreeModelsSummary = "内置 Seed-2.1-Turbo、Seed-Code、DeepSeek-V4.1-Flash、GLM-5.2 / 5.3 等；仅内置模型扣积分，BYOK 不扣",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "Seed-2.1-Turbo", Rate = "免费 5 折 / 会员 2.5 折", Note = "自家主力" },
                new() { Name = "Seed-Code", Rate = "免费 5 折 / 会员 2.5 折", Note = "代码专用" },
                new() { Name = "DeepSeek-V4.1-Flash", Rate = "闲时 5 折", Note = "错峰更省" },
                new() { Name = "GLM-5.2 / GLM-5.3", Rate = "会员 5 折", Note = "第三方模型" },
            },
            PaidSummary = "Lite ¥49/月（首月 ¥39，2000 积分）、Pro ¥99（首月 ¥69，4000）、Pro+ ¥219（12000）、Ultra ¥699（首月 ¥629，40000）；积分 31 天有效；会员每日签到 150 积分；积分增购 ¥50 / 1000（仅会员）。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "Lite", Price = "¥49/月（首月 ¥39）", Quota = "2000 积分/月", Note = "入门" },
                new() { Name = "Pro", Price = "¥99/月（首月 ¥69）", Quota = "4000 积分/月", Note = "主力" },
                new() { Name = "Pro+", Price = "¥219/月", Quota = "12000 积分/月", Note = "—" },
                new() { Name = "Ultra", Price = "¥699/月（首月 ¥629）", Quota = "40000 积分/月", Note = "重度" },
            },
            MonthlyValueText = "≈ ¥49", ValueBasis = "签到 1500 + 登录 500 = 2000 积分 ≈ Lite 档",
            ValueScore = 27.8, ContinuityScore = 22, ModelScore = 16, EaseScore = 10,
            Verdict = "白嫖最省心的编程 Agent，签到就能月月领 2000 积分。",
            Caveat = "12-14 起免费签到由 100 降为 50；12-22 21:00 后邀请积分活动结束；积分 31 天到期不结转。",
            SourceName = "TRAE 官方计费文档", SourceUrl = "https://docs.trae.cn/ide_plans-and-billing",
        },
        new()
        {
            Id = "zhipu", Name = "智谱 GLM", Vendor = "智谱 AI", Category = "API 平台",
            LogoId = "zhipu", Accent = "#3B5BFF", Tagline = "8 款 Flash 模型长期免费 + ZCode 5 天 800 万/天",
            Daily = "ZCode 新用户前 5 天，每日 800 万 tokens（GLM-5.4 300 万 + GLM-5.3-Flash 500 万）",
            Monthly = "长期：8 款 Flash 模型输入输出全免费（不公示上限）；一次性：体验卡 2000 积分 + ZCode 4000 万 tokens",
            Expiry = "体验卡用完即止；ZCode 体验 5 天；免费 Flash 模型长期",
            SignIn = "无签到",
            NewGift = "GLM Coding Plan 体验卡 2,000 积分（GLM-5.4 / 5.3 / 5.3-Flash 可用）",
            FreeModelsSummary = "8 款长期免费模型（文本 / 视觉 / 图像 / 视频）+ ZCode 体验期旗舰",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "GLM-4.7-Flash", Rate = "免费", Note = "200K 上下文，文本主力" },
                new() { Name = "GLM-4-Flash-250414", Rate = "免费", Note = "128K 上下文" },
                new() { Name = "GLM-Z1-Flash", Rate = "免费", Note = "推理模型，128K" },
                new() { Name = "GLM-4.6V-Flash / 4V-Flash / 4.1V-Thinking-Flash", Rate = "免费", Note = "视觉理解" },
                new() { Name = "CogView-3-Flash", Rate = "免费", Note = "文生图" },
                new() { Name = "CogVideoX-Flash", Rate = "免费", Note = "文生视频" },
                new() { Name = "GLM-5.4（ZCode 体验）", Rate = "5 天 300 万/日", Note = "系数 输入 4.6 / 缓存 1.1 / 输出 16" },
                new() { Name = "GLM-5.3-Flash（ZCode 体验）", Rate = "5 天 500 万/日", Note = "系数 2.3 / 0.56 / 8" },
            },
            PaidSummary = "GLM Coding Plan：Lite ¥118/月（5h 2000 / 周 10000 积分）、Pro ¥538（12000 / 60000）、Max ¥1078（28000 / 140000）；非高峰（工作日 14–18 点以外）按 50% 扣。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "Lite", Price = "¥118/月", Quota = "5h 2000 · 周 10000 积分", Note = "GLM-5.4 / 5.3 / 5.3-Flash" },
                new() { Name = "Pro", Price = "¥538/月", Quota = "5h 12000 · 周 60000 积分", Note = "—" },
                new() { Name = "Max", Price = "¥1078/月", Quota = "5h 28000 · 周 140000 积分", Note = "—" },
            },
            MonthlyValueText = "≈ ¥70", ValueBasis = "8 款免费模型估值 + 体验卡 2000 积分与 ZCode 5 天折算",
            ValueScore = 31.1, ContinuityScore = 20, ModelScore = 15, EaseScore = 8,
            Verdict = "免费 Flash 系列长期在线，写代码、图片、视频各有免费型号。",
            Caveat = "免费模型不保证并发；体验卡和 ZCode 体验都是限时羊毛，不是长期额度；国内站需实名。",
            SourceName = "智谱开放平台官方定价页", SourceUrl = "https://docs.bigmodel.cn/cn/guide/start/pricing",
        },
        new()
        {
            Id = "modelscope", Name = "魔搭 ModelScope", Vendor = "阿里 · 魔搭社区", Category = "API 平台",
            LogoId = "modelscope", Accent = "#5B5FEF", Tagline = "每天 250 魔粒，42 款开源模型免费调",
            Daily = "每日登录 200 魔粒 + 绑定阿里云 50 = 250 魔粒（24 小时有效）",
            Monthly = "约 7,500 魔粒/月",
            Expiry = "24 小时有效，每日 0 点重置",
            SignIn = "登录即领 200 魔粒/天（相当于签到）",
            NewGift = "无额外新户礼",
            FreeModelsSummary = "42+ 款热门开源模型（Qwen、DeepSeek、GLM、Kimi、MiniMax 等），OpenAI 兼容端点",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "轻量模型", Rate = "0.5 魔粒/次", Note = "250 魔粒 ≈ 500 次/天" },
                new() { Name = "标准模型", Rate = "1 魔粒/次", Note = "250 魔粒 ≈ 250 次/天" },
                new() { Name = "旗舰模型", Rate = "2 魔粒/次", Note = "250 魔粒 ≈ 125 次/天" },
            },
            PaidSummary = "无付费订阅，额度用完换平台或按量采购其他服务。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "无包月", Price = "¥0", Quota = "纯免费社区", Note = "没有付费档" },
            },
            MonthlyValueText = "≈ ¥40", ValueBasis = "7,500 魔粒/月 ≈ 7,500 次标准调用，按轻量模型市价估算",
            ValueScore = 26.0, ContinuityScore = 24, ModelScore = 15, EaseScore = 7,
            Verdict = "开源模型最全的免费入口，规模不大但天天都有。",
            Caveat = "需实名 + 绑定阿里云（含邮箱验证）；早期「每日 2,000 次」已改为魔粒制；英文文档单模型 200 次/日与中文口径冲突。",
            SourceName = "魔搭社区官方公告", SourceUrl = "https://modelscope.cn/posts/440261",
        },
        new()
        {
            Id = "codearts", Name = "华为云 CodeArts 码道", Vendor = "华为云", Category = "编程 Agent",
            LogoId = "codearts", Accent = "#C7292B", Tagline = "体验版天天送 50 积分，旗舰模型每月还能体验 10 次",
            Daily = "每日赠送 50 积分（当日有效）",
            Monthly = "约 1,500 积分/月（体验版长期免费）",
            Expiry = "当日有效，不结转",
            SignIn = "无独立签到，登录即送 50/天",
            NewGift = "新用户注册 300 积分（30 天）+ 学生认证 4,000 积分（90 天），以活动页为准",
            FreeModelsSummary = "按系数扣积分：OpenPangu-2.1-Pro 0.07×、GLM-5.3-Flash 0.08× 起；旗舰模型体验版每月 10 次",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "OpenPangu-2.1-Pro", Rate = "0.07×", Note = "最便宜" },
                new() { Name = "GLM-5.3-Flash", Rate = "0.08×", Note = "—" },
                new() { Name = "DeepSeek-V4.1-Flash", Rate = "0.12–0.18×", Note = "—" },
                new() { Name = "GLM-5.3 / GLM-5.2", Rate = "0.79× / 0.7×", Note = "—" },
                new() { Name = "Kimi-K3.1-Pro / Kimi-K3", Rate = "1.63× / 2.38×", Note = "—" },
                new() { Name = "智速模式", Rate = "0.18×", Note = "快速档" },
            },
            PaidSummary = "轻享 ¥39（800 + 50/日 = 2300 积分/月）、畅享 ¥98（2000 + 100/日 = 5000）、优享 ¥198（4000 + 100/日 = 7000）、尊享 ¥898（18000 + 150/日 = 22500）。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "轻享", Price = "¥39/月", Quota = "800 + 50/日 = 2300 积分/月", Note = "—" },
                new() { Name = "畅享", Price = "¥98/月", Quota = "2000 + 100/日 = 5000 积分/月", Note = "—" },
                new() { Name = "优享", Price = "¥198/月", Quota = "4000 + 100/日 = 7000 积分/月", Note = "—" },
                new() { Name = "尊享", Price = "¥898/月", Quota = "18000 + 150/日 = 22500 积分/月", Note = "—" },
            },
            MonthlyValueText = "≈ ¥25", ValueBasis = "1500 积分/月，按轻享档折算",
            ValueScore = 21.8, ContinuityScore = 20, ModelScore = 15, EaseScore = 8,
            Verdict = "国产算力 + 低价 Flash 模型，1500 积分能跑很多次。",
            Caveat = "11-28 起新套餐：体验版由 500 积分/月改为每日 50；原「注册送 300 积分」已下线；需实名。",
            SourceName = "华为云 CodeArts 定价页", SourceUrl = "https://codearts.huaweicloud.com/pricing.html",
        },
        new()
        {
            Id = "workbuddy", Name = "WorkBuddy", Vendor = "腾讯", Category = "编程 Agent",
            LogoId = "workbuddy", Accent = "#16A6C9", Tagline = "每月 500 积分 + 限免全模型，注册就能用",
            Daily = "无签到",
            Monthly = "体验版 500 积分/月",
            Expiry = "每月重置（限免期结束后以官方为准）",
            SignIn = "无签到",
            NewGift = "邀请好友最高 650 积分/人",
            FreeModelsSummary = "Auto 模型调度限免全模型：Hy4、Hy4 flash、GLM-5.4、MiniMax-M4、Step-5、DeepSeek-V4 等",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "Hy4", Rate = "×0.29", Note = "腾讯混元" },
                new() { Name = "Hy4 Flash", Rate = "×0.00（免费路由）", Note = "限免至 12-31" },
                new() { Name = "DeepSeek-V4.1-Flash", Rate = "×0.11", Note = "—" },
                new() { Name = "DeepSeek-V4-Pro", Rate = "×0.51", Note = "—" },
                new() { Name = "GLM-5.4 / GLM-5.3", Rate = "×0.69", Note = "—" },
                new() { Name = "GLM-5.3-Flash / GLM-5.2", Rate = "×0.08 / ×0.79", Note = "—" },
                new() { Name = "Space-Bunny", Rate = "×0.08", Note = "—" },
            },
            PaidSummary = "标准 ¥99/月（连续 ¥70）：4000 积分（2000+2000 限时）；高级 ¥199（¥140）：9000（4000+5000）；旗舰 ¥999（¥700）：50000（20000+30000）。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "标准", Price = "¥99/月（连续 ¥70）", Quota = "4000 积分/月", Note = "限时加赠 2000" },
                new() { Name = "高级", Price = "¥199/月（¥140）", Quota = "9000 积分/月", Note = "限时加赠 5000" },
                new() { Name = "旗舰", Price = "¥999/月（¥700）", Quota = "50000 积分/月", Note = "限时加赠 30000" },
            },
            MonthlyValueText = "≈ ¥12", ValueBasis = "500 积分/月，按标准档折算",
            ValueScore = 15.7, ContinuityScore = 20, ModelScore = 17, EaseScore = 9,
            Verdict = "额度不大但零门槛，配合限免补全和全模型调度很香。",
            Caveat = "体验版无 CLI 权限（标准版起才开放）；500 积分的限免结束时间官方未公布。",
            SourceName = "WorkBuddy 官方定价文档", SourceUrl = "https://www.workbuddy.cn/docs/workbuddy/Pricing",
        },
        new()
        {
            Id = "kimi", Name = "Kimi", Vendor = "月之暗面", Category = "通用助手",
            LogoId = "kimi", Accent = "#16171A", Tagline = "网页 / App 免费能用 K3.1 Pro，但没有 API 免费额度",
            Daily = "免费版有限使用（1 并发、定时任务 2 个）",
            Monthly = "无公开月度积分口径",
            Expiry = "—",
            SignIn = "无签到",
            NewGift = "无",
            FreeModelsSummary = "网页 / App 可用 K3.1 Pro；Kimi Code 不支持免费用户",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "Kimi K3.1 Pro", Rate = "免费版有限使用", Note = "1 并发；API 无免费额度" },
            },
            PaidSummary = "会员 Go ¥49、Plus ¥99、Pro ¥199、Max ¥699、Ultra ¥1399（年付折合 ¥39 / 79 / 159 / 559 / 1119）；Agent 额度 1× / 2× / 4× / 14× / 28×；Kimi Code 从 Plus 起。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "Go", Price = "¥49/月", Quota = "1× Agent 额度", Note = "—" },
                new() { Name = "Plus", Price = "¥99/月", Quota = "2× Agent 额度", Note = "起含 Kimi Code" },
                new() { Name = "Pro", Price = "¥199/月", Quota = "4× Agent 额度", Note = "含 K3.1 Pro Highspeed、1M 上下文" },
                new() { Name = "Max", Price = "¥699/月", Quota = "14×", Note = "—" },
                new() { Name = "Ultra", Price = "¥1399/月", Quota = "28×", Note = "—" },
            },
            MonthlyValueText = "≈ ¥10", ValueBasis = "网页 / App 免费版估值，无 API 免费额度",
            ValueScore = 14.3, ContinuityScore = 22, ModelScore = 13, EaseScore = 10,
            Verdict = "免费只能聊天，想跑 Agent / API 得开会员。",
            Caveat = "免费版并发和定时任务数量受限；API 与 Kimi Code 无免费额度。",
            SourceName = "Kimi 会员说明", SourceUrl = "https://www.kimi.com/help/membership/membership-overview",
        },
        new()
        {
            Id = "siliconflow", Name = "硅基流动 SiliconFlow", Vendor = "硅基流动", Category = "API 平台",
            LogoId = "siliconflow", Accent = "#7C3AED", Tagline = "9B 及以下开源模型永久免费不限量",
            Daily = "免费模型不限量",
            Monthly = "永久免费：9B 及以下开源模型不限量；新用户注册约 ¥14 额度 + 实名 16 元代金券（180 天）",
            Expiry = "代金券 180 天有效；免费模型长期",
            SignIn = "无签到",
            NewGift = "注册约 ¥14 额度；实名「认证专享礼」16 元通用代金券",
            FreeModelsSummary = "9B 及以下开源模型永久免费：GLM-4-9B、GLM-Z1-9B、Hunyuan-MT-7B、PaddleOCR-VL、bge-m3、Kolors、SenseVoice 等",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "THUDM/GLM-4-9B-0414", Rate = "永久免费", Note = "不限量" },
                new() { Name = "GLM-Z1-9B-0414", Rate = "永久免费", Note = "不限量" },
                new() { Name = "tencent/Hunyuan-MT-7B", Rate = "永久免费", Note = "翻译" },
                new() { Name = "PaddleOCR-VL-1.5 / bge-m3 / Kolors / SenseVoiceSmall", Rate = "永久免费", Note = "OCR、向量、绘图、语音" },
            },
            PaidSummary = "付费按量：DeepSeek-V4-Pro / Flash、Kimi K2.7 / K2.6、MiniMax-M2.5、Qwen3.5 / 3.6 等；无包月。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "按量付费", Price = "按 token 计费", Quota = "无月包", Note = "代金券可抵" },
            },
            MonthlyValueText = "≈ ¥8", ValueBasis = "16 元代金券摊到 6 个月 + 免费小模型估值",
            ValueScore = 12.7, ContinuityScore = 25, ModelScore = 11, EaseScore = 8,
            Verdict = "小模型全家桶永久免费，OCR、语音、向量检索随便跑。",
            Caveat = "免费只限 9B 及以下模型；大模型按量付费；实名礼活动到 12-31。",
            SourceName = "硅基流动官方模型文档", SourceUrl = "https://docs.siliconflow.com/quickstart/models",
        },
        new()
        {
            Id = "antling", Name = "蚂蚁百灵 Ant Ling", Vendor = "蚂蚁集团", Category = "API 平台",
            LogoId = "antling", Accent = "#1677FF", Tagline = "每月 1 号发 10 元 Token 券，自动到账",
            Daily = "无",
            Monthly = "每月 1 日发 10 元 Token 抵扣券（当月有效，不结转）",
            Expiry = "当月有效；新用户 20 元券 60 天有效",
            SignIn = "无签到",
            NewGift = "新用户注册 20 元 Token 消费券（60 天）",
            FreeModelsSummary = "Ling-3.2-flash（输入 ¥2 / 输出 ¥6 / 缓存 ¥0.4 每百万，1M 上下文）、Ling-3.1 / 3.0-flash 限时 2.5–2.8 折、Ring-2.6-1T；兼容 OpenAI / Anthropic",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "Ling-3.2-flash", Rate = "抵扣券可抵", Note = "1M 上下文" },
                new() { Name = "Ling-3.1-flash / Ling-3.0-flash", Rate = "限时 2.5–2.8 折", Note = "—" },
                new() { Name = "Ring-2.6-1T", Rate = "抵扣券可抵", Note = "旗舰" },
            },
            PaidSummary = "按量付费；若想包月，可看蚂蚁数科 Token Plan（另有一条）。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "按量", Price = "Ling-3.2-flash ¥2 / ¥6 每百万", Quota = "无月包", Note = "缓存 ¥0.4 / 百万" },
            },
            MonthlyValueText = "≈ ¥10", ValueBasis = "每月 10 元抵扣券",
            ValueScore = 14.3, ContinuityScore = 22, ModelScore = 14, EaseScore = 6,
            Verdict = "每月自动发 10 元券，白嫖党定个 1 号闹钟就行。",
            Caveat = "10 元券当月有效；需要绑定支付宝（自动扣费），超量会自动扣钱，记得关掉自动续费。",
            SourceName = "蚂蚁百灵开放平台文档", SourceUrl = "https://developer.ant-ling.com/zh-CN/docs/faq/",
        },
        new()
        {
            Id = "qoder", Name = "Qoder", Vendor = "阿里", Category = "编程 Agent",
            LogoId = "qoder", Accent = "#6C3BFF", Tagline = "新号直接给 2 周 Pro 试用 + 300 Credits",
            Daily = "无",
            Monthly = "无长期月额度（新号一次性 2 周 Pro 试用 + 300 Credits）",
            Expiry = "试用 14 天，到期回落 Free，未用 Credits 失效",
            SignIn = "无签到",
            NewGift = "14 天 Pro 试用 + 300 Credits（每用户仅一次）；开源贡献者可申请 Developer Pass Ultra（1 个月 Ultra 含 20,000 Credits，审核 5–7 个工作日）",
            FreeModelsSummary = "基础模型有限消息 + 支持 BYOK；Step 5 计费系数 0.3× → 0.18× 限时",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "基础模型", Rate = "有限免费消息", Note = "Free 档可用" },
                new() { Name = "Step 5", Rate = "0.3× → 0.18×（限时）", Note = "Credits 消耗" },
            },
            PaidSummary = "CN：Pro ¥59/月 2000 Credits、Pro+ ¥169 6000、Ultra ¥559 20000；国际版 Lite $10 1000、Pro $20、Pro+ $60、Ultra $200；Credits 当期有效不结转。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "Pro", Price = "¥59/月", Quota = "2000 Credits", Note = "—" },
                new() { Name = "Pro+", Price = "¥169/月", Quota = "6000 Credits", Note = "—" },
                new() { Name = "Ultra", Price = "¥559/月", Quota = "20000 Credits", Note = "—" },
            },
            MonthlyValueText = "≈ ¥21", ValueBasis = "300 Credits 按 Pro 档折算的一次性价值",
            ValueScore = 20.3, ContinuityScore = 9, ModelScore = 12, EaseScore = 10,
            Verdict = "新号两周 Pro 全功能白嫖，适合薅完即走。",
            Caveat = "试用只有 14 天且每用户仅一次；不升级到期未用 Credits 作废；虚拟环境不计入资格。",
            SourceName = "Qoder 官方定价文档", SourceUrl = "https://docs.qoder.com/zh/account/pricing",
        },
        new()
        {
            Id = "qwen", Name = "阿里云百炼（通义千问）", Vendor = "阿里云", Category = "API 平台",
            LogoId = "qwen", Accent = "#6E5BFF", Tagline = "新户每模型 100 万 tokens，90 天有效",
            Daily = "无（OAuth 认证另有独立额度：每天 2,000 次调用）",
            Monthly = "每模型 100 万 tokens（一次性，90 天），常见模型约 20 款",
            Expiry = "开通起 90 天；仅华北 2（北京）地域",
            SignIn = "无签到",
            NewGift = "每模型 100 万 tokens（首次开通自动发放）",
            FreeModelsSummary = "qwen3.7-flash、qwen3.7-max、qwen3.8-max-0902、qwen4-max、deepseek-v4.1-flash-1017、deepseek-v4-pro、kimi-k3、qwen3.8-omni-flash 等",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "qwen3.7-flash", Rate = "100 万 tokens 免费", Note = "轻量主力" },
                new() { Name = "qwen3.7-max / qwen3.8-max-0902 / qwen4-max", Rate = "各 100 万 tokens", Note = "旗舰" },
                new() { Name = "deepseek-v4.1-flash-1017 / deepseek-v4-pro", Rate = "各 100 万 tokens", Note = "第三方" },
                new() { Name = "kimi-k3", Rate = "100 万 tokens", Note = "第三方" },
                new() { Name = "qwen3.8-omni-flash", Rate = "100 万 tokens", Note = "全模态" },
            },
            PaidSummary = "Coding Plan Pro ¥200/月（6000 请求/5h、45000/周、90000/月；首月 ¥39.9 限量）；Token Plan 为积分制。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "Coding Plan Pro", Price = "¥200/月（首月 ¥39.9）", Quota = "6000/5h · 45000/周 · 90000/月", Note = "qwen3.7-plus、kimi-k2.5、glm-5、MiniMax-M2.5 等" },
            },
            MonthlyValueText = "≈ ¥7", ValueBasis = "约 20 款模型 × 100 万 tokens ÷ 3 个月，按 ¥1/百万 保守折算",
            ValueScore = 11.7, ContinuityScore = 12, ModelScore = 17, EaseScore = 8,
            Verdict = "模型池最宽的阿里云一次性新户礼，记得开北京地域。",
            Caveat = "未实名不发额度；10-29 起三批模型的新人额度已下架，领取前先在「免费额度」页确认；仅华北 2。",
            SourceName = "阿里云百炼《新人免费额度》", SourceUrl = "https://help.aliyun.com/zh/model-studio/new-free-quota",
        },
        new()
        {
            Id = "comate", Name = "百度 Comate 文心快码", Vendor = "百度", Category = "编程 Agent",
            LogoId = "comate", Accent = "#2932E1", Tagline = "个人标准版免费，注册送 5000 积分",
            Daily = "无",
            Monthly = "个人标准版免费；首次注册赠 5,000 积分",
            Expiry = "注册礼以领取页为准（曾为 7 天有效）",
            SignIn = "无签到",
            NewGift = "5,000 积分",
            FreeModelsSummary = "DeepSeek V4 Flash / Pro、GLM-4.7 / 5 系列、Kimi-K2.5 / 2.6、MiniMax-M2.5 / 2.7 / M3",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "智能补全", Rate = "个人标准版不限", Note = "基础功能免费" },
                new() { Name = "DeepSeek V4 Flash / Pro", Rate = "积分消耗", Note = "—" },
                new() { Name = "GLM 5 系列 / Kimi / MiniMax", Rate = "积分消耗", Note = "—" },
            },
            PaidSummary = "Pro ¥59/月 25,000 积分；Max ¥199/月 100,000 积分；限时 Max 档 Auto-Free 不限量至 12-31。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "Pro", Price = "¥59/月", Quota = "25,000 积分", Note = "—" },
                new() { Name = "Max", Price = "¥199/月", Quota = "100,000 积分", Note = "限时 Auto-Free 不限量至 12-31" },
            },
            MonthlyValueText = "≈ ¥12", ValueBasis = "5,000 积分按 Pro 档折算（一次性）",
            ValueScore = 15.7, ContinuityScore = 8, ModelScore = 13, EaseScore = 10,
            Verdict = "补全不限量是亮点，注册积分适合短跑。",
            Caveat = "注册积分有效期以领取页为准；Auto-Free 不限量仅限付费 Max 档。",
            SourceName = "百度 Comate 官方定价页", SourceUrl = "https://comate.baidu.com/zh/pricing",
        },
        new()
        {
            Id = "qianfan", Name = "百度千帆", Vendor = "百度智能云", Category = "API 平台",
            LogoId = "qianfan", Accent = "#2468F2", Tagline = "每款预置模型 100 万 tokens + 实名再送 20 元券",
            Daily = "无",
            Monthly = "每款预置模型 100 万 tokens（3 个月）+ 20 元券（1 个月）",
            Expiry = "模型额度 3 个月；代金券 1 个月",
            SignIn = "无签到",
            NewGift = "每模型 100 万 tokens（在线推理）；实名赠 20 元无门槛券",
            FreeModelsSummary = "文心 ERNIE 系列 + DeepSeek、GLM、Kimi 等预置模型",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "预置模型（每款）", Rate = "100 万 tokens 免费", Note = "仅在线推理，3 个月" },
            },
            PaidSummary = "Token Plan：Mini ¥9.9（1400 积分 / 1000 万 token）、Lite ¥39（11500 积分 / 4200 万 token）、Standard ¥100、Pro ¥200、Max ¥600。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "Mini", Price = "¥9.9/月", Quota = "1400 积分 / 1000 万 token", Note = "—" },
                new() { Name = "Lite", Price = "¥39/月", Quota = "11500 积分 / 4200 万 token", Note = "—" },
                new() { Name = "Standard / Pro / Max", Price = "¥100 / ¥200 / ¥600", Quota = "逐级递增", Note = "—" },
            },
            MonthlyValueText = "≈ ¥7", ValueBasis = "每模型 100 万 tokens 摊到 3 个月 + 20 元券摊销",
            ValueScore = 11.7, ContinuityScore = 12, ModelScore = 14, EaseScore = 9,
            Verdict = "预置模型多，新户每款都能领 100 万 tokens。",
            Caveat = "免费额度只抵在线推理；代金券 1 个月过期不结转。",
            SourceName = "百度智能云千帆新用户权益文档", SourceUrl = "https://cloud.baidu.com/doc/qianfan/s/Imi2rpirg",
        },
        new()
        {
            Id = "antsk", Name = "蚂蚁数科 Token Plan", Vendor = "蚂蚁数科", Category = "API 平台",
            LogoId = "antsk", Accent = "#1A70FF", Tagline = "新用户 1000 Credits，探索版才 ¥29 月付",
            Daily = "无",
            Monthly = "无长期月免费（新用户一次性 1,000 Credits + 邀请 2,000 Credits）",
            Expiry = "邀请部分 1 个月有效",
            SignIn = "无签到",
            NewGift = "新用户 1,000 Credits；每邀一人 2,000 Credits",
            FreeModelsSummary = "20+ 模型：DeepSeek-V4.1-Flash-1214、MiniMax-M4、GLM-5.4、Qwen、Kimi、StepFun、Ling",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "DeepSeek-V4.1-Flash-1214", Rate = "Credits 消耗", Note = "—" },
                new() { Name = "MiniMax-M4 / GLM-5.4", Rate = "Credits 消耗", Note = "—" },
                new() { Name = "Qwen / Kimi / StepFun / Ling", Rate = "Credits 消耗", Note = "—" },
            },
            PaidSummary = "探索版 ¥29/月 3,750 Credits。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "探索版", Price = "¥29/月", Quota = "3,750 Credits", Note = "—" },
            },
            MonthlyValueText = "≈ ¥8", ValueBasis = "1,000 Credits 按探索版折算（一次性）",
            ValueScore = 12.7, ContinuityScore = 9, ModelScore = 16, EaseScore = 8,
            Verdict = "入门价最低的订阅之一，新户 Credits 够试跑一圈。",
            Caveat = "免费 Credits 是一次性的，邀请赠送的 Credits 1 个月有效。",
            SourceName = "蚂蚁数科 Token Plan 新客活动说明", SourceUrl = "https://www.aipromonow.com/promos/ant-digital-maas-new-user-free-credits",
        },
        new()
        {
            Id = "tokenhub", Name = "腾讯云 TokenHub", Vendor = "腾讯云", Category = "API 平台",
            LogoId = "tokenhub", Accent = "#006EFF", Tagline = "每语言模型 100 万 tokens，有效期 1 年",
            Daily = "无",
            Monthly = "新用户每语言 / 多模态模型 100 万 tokens 免费体验（每人一次，1 年有效）",
            Expiry = "1 年（活动至 12-31）",
            SignIn = "无签到",
            NewGift = "每模型 100 万 tokens；3D 系列 100 credits",
            FreeModelsSummary = "DeepSeek-V4-Pro / Flash、GLM-5.3 / 5.2 / 5、Kimi-K2.6 / K3.1 Pro、MiniMax-M3、Hunyuan Hy4 / Hy4 flash",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "每语言模型", Rate = "100 万 tokens（1 年）", Note = "主账号维度，每人一次" },
            },
            PaidSummary = "Token Plan 个人版：Lite ¥39/月 780 积分、Standard ¥99 1980、Pro ¥299 5980、Max ¥599 11980。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "Lite", Price = "¥39/月", Quota = "780 积分", Note = "—" },
                new() { Name = "Standard", Price = "¥99/月", Quota = "1980 积分", Note = "—" },
                new() { Name = "Pro", Price = "¥299/月", Quota = "5980 积分", Note = "—" },
                new() { Name = "Max", Price = "¥599/月", Quota = "11980 积分", Note = "—" },
            },
            MonthlyValueText = "≈ ¥2", ValueBasis = "每模型 100 万 tokens 摊到 12 个月",
            ValueScore = 5.0, ContinuityScore = 15, ModelScore = 16, EaseScore = 8,
            Verdict = "有效期一年，适合当备用 API 池。",
            Caveat = "活动到 12-31；每人一次，主账号维度。",
            SourceName = "腾讯云 TokenHub 官方文档", SourceUrl = "https://cloud.tencent.com/document/product/1823/130060",
        },
        new()
        {
            Id = "minimax", Name = "MiniMax", Vendor = "MiniMax", Category = "通用助手",
            LogoId = "minimax", Accent = "#FF4D4F", Tagline = "Code Free 可以免费用 M3.1 Flash，仅限体验",
            Daily = "无",
            Monthly = "Code Free 免费档：有限体验 M3.1 Flash",
            Expiry = "—",
            SignIn = "无签到",
            NewGift = "无",
            FreeModelsSummary = "M3.1 Flash（仅限 Code 免费档）；不含 M4",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "MiniMax M3.1 Flash", Rate = "免费档有限体验", Note = "不含 M4；免费档不支持外部订阅 Key" },
            },
            PaidSummary = "Token Plan：Plus ¥49/月、Max ¥119/月、Ultra ¥469/月；M Plan：Go ¥49、Explore ¥119、Build ¥469、Scale ¥1299。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "Token Plan Plus / Max / Ultra", Price = "¥49 / ¥119 / ¥469", Quota = "5h 固定窗口 + 周窗口", Note = "覆盖 M3 / M2.7 / 图像 / 语音" },
                new() { Name = "M Plan Go", Price = "¥49/月", Quota = "—", Note = "支持 M4、M3.1 Flash、DeepSeek V4.1 Flash、外部订阅 Key" },
                new() { Name = "M Plan Explore / Build / Scale", Price = "¥119 / ¥469 / ¥1299", Quota = "—", Note = "—" },
            },
            MonthlyValueText = "≈ ¥5", ValueBasis = "Code Free 档体验估值",
            ValueScore = 9.6, ContinuityScore = 14, ModelScore = 10, EaseScore = 10,
            Verdict = "免费口子很窄，想用 M4 只能上 M Plan。",
            Caveat = "Code Free 不含 M4；付费分 Token Plan 与 M Plan 两套，买前看清。",
            SourceName = "MiniMax 官方 Token Plan 定价文档", SourceUrl = "https://platform.minimaxi.com/docs/guides/pricing-token-plan",
        },
        new()
        {
            Id = "deepseek", Name = "DeepSeek", Vendor = "深度求索", Category = "通用助手",
            LogoId = "deepseek", Accent = "#4D6BFE", Tagline = "网页 / App 免费，开放平台没有免费 API 额度",
            Daily = "—",
            Monthly = "—",
            Expiry = "—",
            SignIn = "—",
            NewGift = "无",
            FreeModelsSummary = "开放平台 API 无免费额度，按量计费；网页 / App 对话免费",
            FreeModels = new List<AiFreeModelRow>
            {
                new() { Name = "开放平台 API", Rate = "无免费额度", Note = "按量计费" },
            },
            PaidSummary = "按量计费，价格以官网定价页为准。",
            PaidPlans = new List<AiPaidPlanRow>
            {
                new() { Name = "按量付费", Price = "按官网定价", Quota = "无免费包", Note = "—" },
            },
            MonthlyValueText = "—", ValueBasis = "开放平台 API 无免费额度",
            ValueScore = 0, ContinuityScore = 0, ModelScore = 0, EaseScore = 0,
            Verdict = "API 一分钱不送，免费只在网页端和 App。",
            Caveat = "本榜唯一 0 分，作为对照：不要指望它白嫖 API。",
            SourceName = "DeepSeek 开放平台", SourceUrl = "https://platform.deepseek.com",
        },
    };
}
