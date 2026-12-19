using System.Text.RegularExpressions;

namespace ClearLens.Models;

/// <summary>
/// 外设品牌识别与归组。
/// 依据两处线索：一是设备 key 的厂商标识（冒号前，如 mchose:v9pro2、rog:…、ps:…），
/// 二是设备名里的品牌词。识别不出来的不硬猜，统一落到「其他外设」。
/// </summary>
public static class PeripheralBrands
{
    public sealed class Brand
    {
        public string Key = "";
        public string Mark = "";       // 品牌字标，画在色块里
        public string Name = "";       // 中文名
        public string Color = "#5B6B85";
        public string[] Words = Array.Empty<string>();
        public string[] Aliases = Array.Empty<string>();   // key 前缀的别名（驱动里同一品牌可能用多个前缀）
        public string Logo => BrandLogos.For(Key) ?? "";   // 矢量图形，没有收录时为空
    }

    public sealed class Group
    {
        public string Key = "";
        public string Mark = "";
        public string Name = "";
        public string Color = "#5B6B85";
        public string Logo = "";       // 品牌矢量图形（24×24 路径数据），没有收录时为空
        public List<PeripheralDevice> Devices = new();

        public int Count => Devices.Count;
        public int LowestPercent => Devices.Where(d => d.Percent.HasValue).Select(d => d.Percent!.Value).DefaultIfEmpty(100).Min();
        public bool HasLow(int threshold) => Devices.Any(d => d.Connected && !d.Charging && d.Percent is int p && p <= threshold);
        public string CountText => Count == 1 ? "1 件设备" : $"{Count} 件设备";
    }

    private static readonly Brand[] All =
    {
        new() { Key = "mchose", Mark = "MCHOSE", Name = "迈从", Color = "#2563EB", Aliases = new[] { "mchose-a5" }, Words = new[] { "mchose", "迈从" } },
        new() { Key = "logitech", Mark = "logitech", Name = "罗技", Color = "#0099D8", Aliases = new[] { "logi", "g435", "g735", "logi-centurion", "logi-g321" }, Words = new[] { "logitech", "罗技", "logi", "g pro", "g502", "g304", "gpw", "mx master", "mx keys", "g915", "g102", "g903", "k380", "m720" } },
        new() { Key = "razer", Mark = "RAZER", Name = "雷蛇", Color = "#3FBF2C", Aliases = new[] { "blackshark", "barracuda" }, Words = new[] { "razer", "雷蛇", "deathadder", "viper", "kraken", "blackshark", "basilisk", "barracuda" } },
        new() { Key = "roccat", Mark = "ROCCAT", Name = "冰豹", Color = "#0EA5C6", Words = new[] { "roccat", "冰豹" } },
        new() { Key = "steelseries", Mark = "STEELSERIES", Name = "赛睿", Color = "#E2522B", Words = new[] { "steelseries", "赛睿", "arctis", "aerox", "rival" } },
        new() { Key = "corsair", Mark = "CORSAIR", Name = "海盗船", Color = "#D4A900", Words = new[] { "corsair", "海盗船", "virtuoso", "hs80", "k70" } },
        new() { Key = "hyperx", Mark = "HyperX", Name = "极度未知", Color = "#D6002A", Words = new[] { "hyperx", "cloud ii", "cloud alpha", "pulsefire" } },
        new() { Key = "rog", Mark = "ROG", Name = "ROG 玩家国度", Color = "#FF2E4D", Words = new[] { "rog", "玩家国度", "republic of gamers" } },
        new() { Key = "zowie", Mark = "ZOWIE", Name = "卓威", Color = "#E2231A", Words = new[] { "zowie", "卓威" } },
        new() { Key = "playstation", Mark = "PlayStation", Name = "PlayStation", Color = "#0070D1", Aliases = new[] { "ps", "pslink" }, Words = new[] { "playstation", "dualsense", "dualshock", "dual sense", "dual shock", "ps5", "ps4", "inzone" } },
        new() { Key = "sony", Mark = "SONY", Name = "索尼", Color = "#1F2937", Aliases = new[] { "sonymdr" }, Words = new[] { "sony", "索尼", "wh-1000", "wf-1000", "xm4", "xm5", "linkbuds", "mdr-" } },
        new() { Key = "apple", Mark = "AirPods", Name = "苹果", Color = "#6E6E73", Aliases = new[] { "airpods" }, Words = new[] { "airpods", "apple", "苹果", "beats", "magic mouse", "magic keyboard" } },
        new() { Key = "samsung", Mark = "SAMSUNG", Name = "三星", Color = "#1428A0", Aliases = new[] { "galaxybuds" }, Words = new[] { "samsung", "三星", "galaxy buds" } },
        new() { Key = "bose", Mark = "BOSE", Name = "Bose", Color = "#111111", Words = new[] { "bose", "qc45", "qc ultra" } },
        new() { Key = "jbl", Mark = "JBL", Name = "JBL", Color = "#FF6A00", Words = new[] { "jbl" } },
        new() { Key = "jabra", Mark = "JABRA", Name = "捷波朗", Color = "#FFC800", Words = new[] { "jabra", "捷波朗", "elite 85", "elite 75" } },
        new() { Key = "sennheiser", Mark = "SENNHEISER", Name = "森海塞尔", Color = "#0D9488", Words = new[] { "sennheiser", "森海", "momentum" } },
        new() { Key = "audiotechnica", Mark = "audio-technica", Name = "铁三角", Color = "#1D4ED8", Words = new[] { "audio-technica", "铁三角", "ath-" } },
        new() { Key = "edifier", Mark = "EDIFIER", Name = "漫步者", Color = "#DC2626", Words = new[] { "edifier", "漫步者", "neobuds" } },
        new() { Key = "moondrop", Mark = "MOONDROP", Name = "水月雨", Color = "#5B8DEF", Words = new[] { "moondrop", "水月雨" } },
        new() { Key = "soundcore", Mark = "soundcore", Name = "声阔", Color = "#00A0E9", Words = new[] { "soundcore", "声阔" } },
        new() { Key = "nothing", Mark = "NOTHING", Name = "Nothing", Color = "#D71920", Words = new[] { "nothing ear", "nothing (", "ear (1)", "ear (2)", "ear (a)", "cmf by nothing" } },
        new() { Key = "astro", Mark = "ASTRO", Name = "Astro", Color = "#00A7E1", Words = new[] { "astro a", "astro gaming" } },
        new() { Key = "huawei", Mark = "HUAWEI", Name = "华为", Color = "#CF0A2C", Words = new[] { "huawei", "华为", "freebuds", "freeclip" } },
        new() { Key = "xiaomi", Mark = "Xiaomi", Name = "小米", Color = "#FF6900", Words = new[] { "xiaomi", "小米", "redmi", "红米" } },
        new() { Key = "oppo", Mark = "OPPO", Name = "OPPO", Color = "#16A34A", Words = new[] { "oppo", "enco" } },
        new() { Key = "vivo", Mark = "vivo", Name = "vivo", Color = "#415FFF", Words = new[] { "vivo", "iqoo", "tws" } },
        new() { Key = "baseus", Mark = "BASEUS", Name = "倍思", Color = "#F59E0B", Words = new[] { "baseus", "倍思" } },
        new() { Key = "ugreen", Mark = "UGREEN", Name = "绿联", Color = "#22C55E", Words = new[] { "ugreen", "绿联" } },
        new() { Key = "microsoft", Mark = "Microsoft", Name = "微软", Color = "#0067B8", Words = new[] { "microsoft", "微软", "surface" } },
        new() { Key = "asus", Mark = "ASUS", Name = "华硕", Color = "#0B2A5B", Words = new[] { "asus", "华硕", "tuf" } },
        new() { Key = "msi", Mark = "MSI", Name = "微星", Color = "#E11D48", Words = new[] { "msi", "微星" } },
        new() { Key = "acer", Mark = "acer", Name = "宏碁", Color = "#7BA600", Words = new[] { "acer", "宏碁", "predator" } },
        new() { Key = "lenovo", Mark = "Lenovo", Name = "联想", Color = "#E2231A", Words = new[] { "lenovo", "联想", "thinkpad", "legion" } },
        new() { Key = "dell", Mark = "DELL", Name = "戴尔", Color = "#007DB8", Words = new[] { "dell", "戴尔", "alienware" } },
        new() { Key = "hp", Mark = "HP", Name = "惠普", Color = "#0096D6", Words = new[] { "hp ", "惠普", "omen" } },
        new() { Key = "coolermaster", Mark = "COOLER MASTER", Name = "酷冷至尊", Color = "#9D6BFF", Words = new[] { "cooler master", "coolermaster", "酷冷" } },
        new() { Key = "redragon", Mark = "REDRAGON", Name = "红龙", Color = "#E60012", Words = new[] { "redragon", "红龙" } },
        new() { Key = "rapoo", Mark = "RAPOO", Name = "雷柏", Color = "#0B5FFF", Words = new[] { "rapoo", "雷柏", "vt9", "v300" } },
        new() { Key = "dareu", Mark = "DAREU", Name = "达尔优", Color = "#FF6A00", Words = new[] { "dareu", "达尔优", "a950", "em901" } },
        new() { Key = "ajazz", Mark = "AJAZZ", Name = "黑爵", Color = "#7C4DFF", Words = new[] { "ajazz", "黑爵" } },
        new() { Key = "a4tech", Mark = "A4TECH", Name = "双飞燕", Color = "#F97316", Words = new[] { "a4tech", "双飞燕" } },
        new() { Key = "bloody", Mark = "BLOODY", Name = "血手幽灵", Color = "#B91C1C", Words = new[] { "bloody", "血手" } },
        new() { Key = "keychron", Mark = "KEYCHRON", Name = "Keychron", Color = "#1F2937", Aliases = new[] { "keychron-kb" }, Words = new[] { "keychron" } },
        new() { Key = "ducky", Mark = "DUCKY", Name = "鸭子", Color = "#D9A400", Words = new[] { "ducky", "鸭子" } },
        new() { Key = "vgn", Mark = "VGN", Name = "VGN", Color = "#6D28D9", Words = new[] { "vgn", "蜻蜓", "vxe" } },
        new() { Key = "atk", Mark = "ATK", Name = "ATK", Color = "#E11D48", Aliases = new[] { "atkkeyboard" }, Words = new[] { "atk gaming", "atk 烈空", "烈空" } },
        new() { Key = "akko", Mark = "AKKO", Name = "艾酷", Color = "#E8465A", Words = new[] { "akko", "艾酷" } },
        new() { Key = "cherry", Mark = "CHERRY", Name = "樱桃", Color = "#C8102E", Words = new[] { "cherry", "樱桃", "hc 2.2" } },
        new() { Key = "wobkey", Mark = "WOBKEY", Name = "Wobkey", Color = "#2D60FF", Words = new[] { "wobkey", "rainy 75", "hi8" } },
        new() { Key = "attackshark", Mark = "ATTACK SHARK", Name = "攻击鲨", Color = "#1E3A8A", Words = new[] { "attack shark", "攻击鲨", "attackshark" } },
        new() { Key = "ardor", Mark = "ARDOR", Name = "Ardor Gaming", Color = "#E4022C", Words = new[] { "ardor gaming", "ardor" } },
        new() { Key = "endorfy", Mark = "ENDORFY", Name = "ENDORFY", Color = "#4A70FF", Words = new[] { "endorfy" } },
        new() { Key = "wooting", Mark = "WOOTING", Name = "Wooting", Color = "#E11D48", Words = new[] { "wooting" } },
        new() { Key = "nuphy", Mark = "NUPHY", Name = "NuPhy", Color = "#0EA5E9", Words = new[] { "nuphy" } },
        new() { Key = "glorious", Mark = "GLORIOUS", Name = "Glorious", Color = "#EC4899", Words = new[] { "glorious", "model o", "model d" } },
        new() { Key = "gwolves", Mark = "G-WOLVES", Name = "G-Wolves", Color = "#C8102E", Words = new[] { "g-wolves", "gwolves", "hts", "hsk", "htx" } },
        new() { Key = "hitscan", Mark = "HITSCAN", Name = "Hitscan", Color = "#0EA5E9", Words = new[] { "hitscan", "hyperlight" } },
        new() { Key = "pulsar", Mark = "PULSAR", Name = "Pulsar", Color = "#06B6D4", Words = new[] { "pulsar", "x2v2", "x2h" } },
        new() { Key = "finalmouse", Mark = "FINALMOUSE", Name = "Finalmouse", Color = "#111827", Words = new[] { "finalmouse", "starlight" } },
        new() { Key = "endgame", Mark = "ENDGAME", Name = "Endgame Gear", Color = "#111827", Words = new[] { "endgame", "op1", "xm1", "xm2" } },
        new() { Key = "wlmouse", Mark = "WLMOUSE", Name = "万灵竞记", Color = "#8B5CF6", Words = new[] { "wlmouse", "wl mouse", "万灵", "beast x" } },
        new() { Key = "lamzu", Mark = "LAMZU", Name = "Lamzu", Color = "#22C55E", Words = new[] { "lamzu", "atlantis", "maya x" } },
        new() { Key = "scyrox", Mark = "SCYROX", Name = "Scyrox", Color = "#0EA5E9", Words = new[] { "scyrox" } },
        new() { Key = "vaxee", Mark = "VAXEE", Name = "VAXEE", Color = "#F97316", Words = new[] { "vaxee", "np-01", "outset" } },
        new() { Key = "ninjutso", Mark = "NINJUTSO", Name = "Ninjutso", Color = "#E11D48", Aliases = new[] { "ninjutso-ten" }, Words = new[] { "ninjutso", "sora" } },
        new() { Key = "steam", Mark = "Steam", Name = "Steam 控制器", Color = "#1A9FFF", Words = new[] { "steam controller", "steam deck" } },
        new() { Key = "beitong", Mark = "BEITONG", Name = "北通", Color = "#00A651", Words = new[] { "beitong", "北通" } },
        new() { Key = "8bitdo", Mark = "8BitDo", Name = "八位堂", Color = "#7C3AED", Words = new[] { "8bitdo", "八位堂" } },
        new() { Key = "gamesir", Mark = "GameSir", Name = "盖世小鸡", Color = "#F59E0B", Words = new[] { "gamesir", "小鸡" } },
        new() { Key = "flydigi", Mark = "Flydigi", Name = "飞智", Color = "#10B981", Words = new[] { "flydigi", "飞智", "八爪鱼", "冰原狼" } },
        new() { Key = "nintendo", Mark = "Nintendo", Name = "任天堂", Color = "#E60012", Aliases = new[] { "switchpro" }, Words = new[] { "nintendo", "任天堂", "joy-con", "pro controller", "switch pro" } },
        new() { Key = "xbox", Mark = "Xbox", Name = "Xbox", Color = "#107C10", Aliases = new[] { "xinput" }, Words = new[] { "xbox" } },
        new() { Key = "thrustmaster", Mark = "THRUSTMASTER", Name = "图马思特", Color = "#D6002A", Words = new[] { "thrustmaster", "图马思特" } },
    };

    private static readonly string[] NeutralPalette = { "#5B6B85", "#3F6FB5", "#6B7C93", "#4C6B8A", "#7A6A9C", "#5E7C74" };

    /// <summary>识别品牌。识别不出来时返回 null，由调用方落到「其他外设」。</summary>
    public static Brand? Match(string? deviceKey, string? deviceName)
    {
        string key = (deviceKey ?? "").Trim();
        string name = (deviceName ?? "").Trim();

        // 1) key 里的厂商标识最可靠：mchose:v9pro2 → mchose；ps:… → playstation
        var vendor = VendorToken(key);
        if (vendor.Length > 0)
        {
            var byVendor = All.FirstOrDefault(b => b.Key.Equals(vendor, StringComparison.OrdinalIgnoreCase)
                || b.Aliases.Any(a => a.Equals(vendor, StringComparison.OrdinalIgnoreCase)));
            if (byVendor != null) return byVendor;
        }

        // 2) 设备名里的品牌词
        if (name.Length > 0)
        {
            foreach (var b in All)
                foreach (var w in b.Words)
                    if (Hit(name, w)) return b;
        }
        return null;
    }

    public static List<Group> BuildGroups(IEnumerable<PeripheralDevice> devices)
    {
        var map = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in devices)
        {
            var brand = Match(d.Key, d.Name);
            string key = brand?.Key ?? ("other:" + FallbackToken(d));
            if (!map.TryGetValue(key, out var g))
            {
                g = brand != null
                    ? new Group { Key = brand.Key, Mark = brand.Mark, Name = brand.Name, Color = brand.Color, Logo = brand.Logo }
                    : new Group { Key = key, Mark = FallbackMark(d), Name = "其他外设", Color = NeutralColor(key) };
                map[key] = g;
            }
            g.Devices.Add(d);
        }

        foreach (var g in map.Values)
            g.Devices = g.Devices.OrderBy(d => (int)d.Kind).ThenByDescending(d => d.Percent ?? -1).ToList();

        return map.Values
            .OrderByDescending(g => g.Count)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static string VendorToken(string key)
    {
        if (key.Length == 0) return "";
        int i = key.IndexOf(':');
        var head = i > 0 ? key[..i] : "";
        head = Regex.Replace(head, @"[^a-zA-Z0-9\-]", "").Trim().ToLowerInvariant();
        return head.Length >= 2 ? head : "";
    }

    private static string FallbackToken(PeripheralDevice d)
    {
        var v = VendorToken(d.Key);
        if (v.Length > 0) return v;
        var n = Regex.Replace(d.Name ?? "", @"[\s\-_]+", "").ToLowerInvariant();
        return n.Length > 0 ? n : d.Kind.ToString().ToLowerInvariant();
    }

    private static string FallbackMark(PeripheralDevice d)
    {
        var v = VendorToken(d.Key);
        if (v.Length > 0) return v.ToUpperInvariant();
        var name = (d.Name ?? "").Trim();
        if (name.Length == 0) return "外设";
        var first = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
        return first.Length > 12 ? first[..12] : first;
    }

    private static string NeutralColor(string key)
    {
        int h = 0;
        foreach (var c in key) h = (h * 31 + c) & 0x7FFFFFFF;
        return NeutralPalette[h % NeutralPalette.Length];
    }

    private static bool Hit(string name, string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return false;
        // 两三个字母的品牌词（HP、ROG）必须整词命中，否则会把 “graphics” 之类误判成 ROG
        if (word.Length <= 3)
            return Regex.IsMatch(name, $@"(^|[^a-zA-Z0-9]){Regex.Escape(word)}([^a-zA-Z0-9]|$)", RegexOptions.IgnoreCase);
        return name.Contains(word, StringComparison.OrdinalIgnoreCase);
    }
}