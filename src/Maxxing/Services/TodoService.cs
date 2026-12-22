using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Maxxing.Services;

public enum TodoPriority
{
    None = 0,
    Low = 1,
    Medium = 2,
    High = 3,
}

public enum TodoRepeat
{
    None = 0,
    Daily = 1,
    Weekdays = 2,
    Weekly = 3,
    Monthly = 4,
    Yearly = 5,
}

public sealed class TodoList
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#2F6BFF";
    public int SortOrder { get; set; }
}

public sealed class TodoItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Note { get; set; } = "";
    public string ListId { get; set; } = TodoData.InboxListId;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    /// <summary>全天任务的日期为当天 00:00；有具体时间时保存完整日期时间。</summary>
    public DateTime? DueAt { get; set; }
    public bool HasDueTime { get; set; }

    public bool ReminderEnabled { get; set; }
    public DateTime? ReminderAt { get; set; }
    public bool ReminderNotified { get; set; }

    public TodoPriority Priority { get; set; }
    public List<string> Tags { get; set; } = new();
    public TodoRepeat Repeat { get; set; }
    public DateTime? CompletedAt { get; set; }

    [JsonIgnore]
    public bool IsCompleted => CompletedAt.HasValue;

    public TodoItem Clone(bool newId = true)
    {
        return new TodoItem
        {
            Id = newId ? Guid.NewGuid().ToString("N") : Id,
            Title = Title,
            Note = Note,
            ListId = ListId,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
            DueAt = DueAt,
            HasDueTime = HasDueTime,
            ReminderEnabled = ReminderEnabled,
            ReminderAt = ReminderAt,
            ReminderNotified = ReminderNotified,
            Priority = Priority,
            Tags = Tags.ToList(),
            Repeat = Repeat,
            CompletedAt = CompletedAt,
        };
    }
}

public sealed class TodoData
{
    public const string InboxListId = "inbox";

    public int Version { get; set; } = 1;
    public List<TodoList> Lists { get; set; } = new();
    public List<TodoItem> Items { get; set; } = new();

    public static TodoData CreateDefault()
    {
        var data = new TodoData();
        data.EnsureDefaults();
        return data;
    }

    public void EnsureDefaults()
    {
        Lists ??= new List<TodoList>();
        Items ??= new List<TodoItem>();

        var seenListIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleanLists = new List<TodoList>();
        foreach (var list in Lists)
        {
            if (list == null) continue;
            if (string.IsNullOrWhiteSpace(list.Id)) list.Id = Guid.NewGuid().ToString("N");
            if (!seenListIds.Add(list.Id)) continue;
            if (string.IsNullOrWhiteSpace(list.Name)) list.Name = "未命名清单";
            if (string.IsNullOrWhiteSpace(list.Color)) list.Color = "#2F6BFF";
            cleanLists.Add(list);
        }
        Lists = cleanLists;

        var inbox = Lists.FirstOrDefault(l => string.Equals(l.Id, InboxListId, StringComparison.OrdinalIgnoreCase));
        if (inbox == null)
        {
            inbox = new TodoList { Id = InboxListId, Name = "收集箱", Color = "#2F6BFF", SortOrder = 0 };
            Lists.Insert(0, inbox);
        }
        else
        {
            inbox.Id = InboxListId;
            if (string.IsNullOrWhiteSpace(inbox.Name)) inbox.Name = "收集箱";
            inbox.Color = string.IsNullOrWhiteSpace(inbox.Color) ? "#2F6BFF" : inbox.Color;
            inbox.SortOrder = 0;
        }
        Lists = Lists
            .OrderBy(l => string.Equals(l.Id, InboxListId, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(l => l.SortOrder)
            .ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var knownListIds = new HashSet<string>(Lists.Select(l => l.Id), StringComparer.OrdinalIgnoreCase);
        var seenItemIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items)
        {
            if (item == null) continue;
            if (string.IsNullOrWhiteSpace(item.Id) || !seenItemIds.Add(item.Id))
            {
                item.Id = Guid.NewGuid().ToString("N");
                seenItemIds.Add(item.Id);
            }
            if (string.IsNullOrWhiteSpace(item.Title)) item.Title = "未命名待办";
            item.Note ??= "";
            item.Tags ??= new List<string>();
            item.Tags = item.Tags
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim().TrimStart('#').ToLowerInvariant())
                .Distinct()
                .ToList();
            if (string.IsNullOrWhiteSpace(item.ListId) || !knownListIds.Contains(item.ListId))
                item.ListId = InboxListId;
            if (item.DueAt.HasValue && !item.HasDueTime)
                item.DueAt = item.DueAt.Value.Date;
            if (!item.DueAt.HasValue)
            {
                item.HasDueTime = false;
                item.ReminderEnabled = false;
                item.ReminderAt = null;
            }
            else if (item.ReminderEnabled)
            {
                item.ReminderAt ??= TodoRules.ComputeReminder(item.DueAt.Value, item.HasDueTime);
            }
        }
        Items = Items.Where(i => i != null).ToList();
    }
}

public static class TodoStore
{
    public static string PathFor(string? dataDir = null)
        => Path.Combine(dataDir ?? Storage.DataDir, "todos.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static TodoData Load(string? dataDir = null)
    {
        string path = PathFor(dataDir);
        try
        {
            if (!File.Exists(path)) return TodoData.CreateDefault();
            string json = File.ReadAllText(path, Encoding.UTF8);
            var data = JsonSerializer.Deserialize<TodoData>(json, JsonOpts);
            if (data == null) throw new JsonException("待办数据为空");
            data.EnsureDefaults();
            return data;
        }
        catch (Exception ex)
        {
            BackupCorrupt(path);
            try { AppLog.Info("待办数据读取失败，已保留损坏副本并使用空数据：" + ex.Message); } catch { }
            return TodoData.CreateDefault();
        }
    }

    public static void Save(TodoData data, string? dataDir = null)
    {
        data.EnsureDefaults();
        string dir = dataDir ?? Storage.DataDir;
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "todos.json");
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    private static void BackupCorrupt(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            string dir = Path.GetDirectoryName(path) ?? "";
            string name = Path.GetFileNameWithoutExtension(path) + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json";
            File.Copy(path, Path.Combine(dir, name), overwrite: true);
        }
        catch { }
    }
}

public sealed class TodoParseResult
{
    public string RawText { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime? DueAt { get; set; }
    public bool HasDueTime { get; set; }
    public TodoPriority Priority { get; set; }
    public List<string> Tags { get; set; } = new();
    public string? ListId { get; set; }
    public TodoRepeat Repeat { get; set; }
    public bool HasRecognizedDate => DueAt.HasValue;
}

/// <summary>
/// 待办快捷录入的轻量自然语言解析：中文日期、时间、#标签、!优先级、+清单、重复规则。
/// </summary>
public static class TodoSmartParser
{
    private readonly record struct Span(int Start, int Length);

    private sealed record DateCandidate(int Start, int Length, DateTime Date, TimeSpan? DefaultTime, TodoRepeat Repeat);

    private static readonly Regex TagRegex = new(@"(?<![A-Za-z0-9_/:：])#([\p{L}\p{N}_\-]+)", RegexOptions.Compiled);

    private static readonly Regex PriorityRegex = new(
        @"(?:[!！]\s*(?<p>高|中|低|[123])|(?<![A-Za-z0-9])[pP](?<p2>[123]))(?=$|\s)",
        RegexOptions.Compiled);

    private static readonly Regex IsoDateRegex = new(@"(?<!\d)(?<y>\d{4})[-/.](?<m>\d{1,2})[-/.](?<d>\d{1,2})(?!\d)", RegexOptions.Compiled);
    private static readonly Regex CnMonthDayRegex = new(@"(?<!\d)(?<m>\d{1,2})月(?<d>\d{1,2})[日号]?", RegexOptions.Compiled);
    private static readonly Regex SlashDateRegex = new(@"(?<![\dA-Za-z/])(?<m>\d{1,2})/(?<d>\d{1,2})(?![\dA-Za-z/])", RegexOptions.Compiled);
    private static readonly Regex NextMonthDayRegex = new(@"下个?月(?<d>\d{1,2})[日号]?", RegexOptions.Compiled);
    private static readonly Regex NamedDayRegex = new(@"大后天|后天|明天|明日|明晚|明早|明晨|今天|今日|今晚|今早|今晨", RegexOptions.Compiled);
    private static readonly Regex WeekdayRegex = new(@"(?:(?<wk>下下|下|本|这)(?:周|星期|礼拜)|(?:周|星期|礼拜))(?<wd>[一二三四五六日天1-7])", RegexOptions.Compiled);
    private static readonly Regex DaysAfterRegex = new(@"(?<n>\d{1,3}|[零〇一二两三四五六七八九十]{1,3})\s*天(?:以)?后", RegexOptions.Compiled);

    private static readonly Regex RepeatDailyRegex = new(@"每(?:天|日)", RegexOptions.Compiled);
    private static readonly Regex RepeatWeekdayRegex = new(@"每个?工作日", RegexOptions.Compiled);
    private static readonly Regex RepeatWeeklyDayRegex = new(@"每(?:周|星期|礼拜)(?<wd>[一二三四五六日天1-7])", RegexOptions.Compiled);
    private static readonly Regex RepeatWeeklyRegex = new(@"每(?:周|星期|礼拜)", RegexOptions.Compiled);
    private static readonly Regex RepeatMonthlyRegex = new(@"每月(?<d>\d{1,2})[日号]?", RegexOptions.Compiled);
    private static readonly Regex RepeatYearlyRegex = new(@"每年(?<m>\d{1,2})月(?<d>\d{1,2})[日号]?", RegexOptions.Compiled);

    private static readonly Regex TimeRegex = new(
        @"(?:(?<period>上午|早上|早晨|清晨|凌晨|中午|下午|傍晚|晚上|夜里|晚间)\s*)?" +
        @"(?:" +
        @"(?<!\d)(?<h1>\d{1,2}|[零〇一二两三四五六七八九十]{1,3})\s*(?:点|时)(?:\s*(?<half>半|一刻|三刻|(?<m1>\d{1,2}|[零〇一二两三四五六七八九十]{1,3})\s*分?))?" +
        @"|(?<!\d)(?<h2>\d{1,2})[:：](?<m2>\d{2})(?!\d)" +
        @"|(?<!\d)(?<h3>\d{1,2})\s*(?<ampm>am|pm)\b" +
        @")",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static TodoParseResult Parse(string? raw, DateTime now, IReadOnlyList<TodoList>? lists = null)
    {
        string original = (raw ?? "").Trim();
        var result = new TodoParseResult { RawText = original };
        if (original.Length == 0) return result;

        string work = original;

        // 1) #标签
        var tagMatches = TagRegex.Matches(work);
        foreach (Match tm in tagMatches)
        {
            string tag = tm.Groups[1].Value.Trim().ToLowerInvariant();
            if (tag.Length > 0 && !result.Tags.Contains(tag)) result.Tags.Add(tag);
        }
        work = RemoveSpans(work, tagMatches.Select(m => new Span(m.Index, m.Length)));

        // 2) +自定义清单（只匹配已经存在的清单名，避免把文本里的 + 误当清单）
        if (lists != null)
        {
            foreach (var list in lists.Where(l => l != null && !string.Equals(l.Id, TodoData.InboxListId, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(l.Name))
                                       .OrderByDescending(l => l.Name.Length))
            {
                var listRe = new Regex(@"(?<![^\s])\+" + Regex.Escape(list.Name.Trim()) + @"(?=$|\s)", RegexOptions.Compiled);
                var lm = listRe.Match(work);
                if (lm.Success)
                {
                    result.ListId = list.Id;
                    work = work.Remove(lm.Index, lm.Length);
                    break;
                }
            }
        }

        // 3) !高 / !中 / !低 / !1~3 / p1~p3
        var pm = PriorityRegex.Match(work);
        if (pm.Success)
        {
            string token = pm.Groups["p"].Success ? pm.Groups["p"].Value : pm.Groups["p2"].Value;
            result.Priority = token switch
            {
                "高" or "1" => TodoPriority.High,
                "中" or "2" => TodoPriority.Medium,
                "低" or "3" => TodoPriority.Low,
                _ => TodoPriority.None,
            };
            work = work.Remove(pm.Index, pm.Length);
        }

        // 4) 日期 / 重复规则（按出现位置最早优先，其次匹配更长）
        var dateMatch = FindDateCandidate(work, now);
        var timeMatch = TimeRegex.Match(work);

        var spansToRemove = new List<Span>();
        DateTime? due = null;
        bool hasTime = false;
        int hour = 0, minute = 0;
        bool hasParsedTime = false;
        if (timeMatch.Success && TryReadTime(timeMatch, out hour, out minute, out _))
        {
            hasParsedTime = true;
            spansToRemove.Add(new Span(timeMatch.Index, timeMatch.Length));
        }

        if (dateMatch != null)
        {
            due = dateMatch.Date.Date;
            result.Repeat = dateMatch.Repeat;
            spansToRemove.Add(new Span(dateMatch.Start, dateMatch.Length));
            if (dateMatch.DefaultTime.HasValue)
            {
                hour = dateMatch.DefaultTime.Value.Hours;
                minute = dateMatch.DefaultTime.Value.Minutes;
                hasTime = true;
            }
        }

        string periodHint = dateMatch?.DefaultTime.HasValue == true
            ? (dateMatch.DefaultTime.Value.Hours >= 17 ? "晚上" : dateMatch.DefaultTime.Value.Hours < 11 ? "早上" : "")
            : "";

        if (hasParsedTime)
        {
            string period = timeMatch.Groups["period"].Success ? timeMatch.Groups["period"].Value : periodHint;
            ApplyTimePeriod(ref hour, period, timeMatch);
            hasTime = true;
            if (!due.HasValue)
            {
                // 只输入了时间：今天还没到就排今天，否则明天
                var candidate = now.Date.AddHours(hour).AddMinutes(minute);
                due = candidate > now ? candidate : candidate.AddDays(1);
            }
            else
            {
                due = due.Value.Date.AddHours(hour).AddMinutes(minute);
            }
        }
        else if (due.HasValue && hasTime)
        {
            // “今晚 / 明早”这类带默认时段但没有写具体钟点的词
            due = due.Value.Date.AddHours(hour).AddMinutes(minute);
        }
        else if (due.HasValue && !hasTime)
        {
            // 全天任务保留日期零点
            due = due.Value.Date;
        }

        if (dateMatch != null && dateMatch.Repeat != TodoRepeat.None && due.HasValue && hasTime && due.Value <= now)
        {
            // “每天 8 点”在上午 10 点输入时，下一次应当是明天 8 点，而不是一条刚创建就逾期的待办
            for (int guard = 0; guard < 400 && due.Value <= now; guard++)
                due = TodoRules.AdvanceDue(due.Value, true, dateMatch.Repeat);
        }

        if (!due.HasValue && result.Repeat != TodoRepeat.None)
        {
            // 只写了“每天”等重复词：从今天起算
            due = now.Date;
        }

        work = RemoveSpans(work, spansToRemove);
        string title = CleanTitle(work);
        result.Title = title.Length > 0 ? title : original;
        result.DueAt = due;
        result.HasDueTime = due.HasValue && hasTime;
        return result;
    }

    private static DateCandidate? FindDateCandidate(string text, DateTime now)
    {
        var candidates = new List<DateCandidate>();

        void AddMatch(Match m, Func<Match, DateCandidate?> map)
        {
            if (!m.Success) return;
            var c = map(m);
            if (c != null) candidates.Add(c);
        }

        // 重复规则优先于普通日期
        AddMatch(RepeatYearlyRegex.Match(text), m =>
        {
            if (!TryInt(m.Groups["m"].Value, out int mo) || !TryInt(m.Groups["d"].Value, out int d)) return null;
            if (mo < 1 || mo > 12 || d < 1 || d > 31) return null;
            var date = NextYearly(now.Date, mo, d);
            return new DateCandidate(m.Index, m.Length, date, null, TodoRepeat.Yearly);
        });
        AddMatch(RepeatMonthlyRegex.Match(text), m =>
        {
            if (!TryInt(m.Groups["d"].Value, out int d) || d < 1 || d > 31) return null;
            var date = NextMonthly(now.Date, d);
            return new DateCandidate(m.Index, m.Length, date, null, TodoRepeat.Monthly);
        });
        AddMatch(RepeatWeeklyDayRegex.Match(text), m =>
        {
            if (!TryWeekday(m.Groups["wd"].Value, out int wd)) return null;
            var date = NextOrTodayWeekday(now.Date, wd);
            return new DateCandidate(m.Index, m.Length, date, null, TodoRepeat.Weekly);
        });
        AddMatch(RepeatWeekdayRegex.Match(text), m =>
        {
            var d = now.Date;
            while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(1);
            return new DateCandidate(m.Index, m.Length, d, null, TodoRepeat.Weekdays);
        });
        AddMatch(RepeatDailyRegex.Match(text), m =>
            new DateCandidate(m.Index, m.Length, now.Date, null, TodoRepeat.Daily));
        AddMatch(RepeatWeeklyRegex.Match(text), m =>
            new DateCandidate(m.Index, m.Length, now.Date, null, TodoRepeat.Weekly));

        AddMatch(IsoDateRegex.Match(text), m =>
        {
            if (!TryInt(m.Groups["y"].Value, out int y) || !TryInt(m.Groups["m"].Value, out int mo) || !TryInt(m.Groups["d"].Value, out int d)) return null;
            if (!TryDate(y, mo, d, out var date)) return null;
            return new DateCandidate(m.Index, m.Length, date, null, TodoRepeat.None);
        });
        AddMatch(CnMonthDayRegex.Match(text), m =>
        {
            if (!TryInt(m.Groups["m"].Value, out int mo) || !TryInt(m.Groups["d"].Value, out int d)) return null;
            var date = NextMonthDay(now.Date, mo, d, allowNextYear: true);
            return date.HasValue ? new DateCandidate(m.Index, m.Length, date.Value, null, TodoRepeat.None) : null;
        });
        AddMatch(SlashDateRegex.Match(text), m =>
        {
            if (!TryInt(m.Groups["m"].Value, out int mo) || !TryInt(m.Groups["d"].Value, out int d)) return null;
            var date = NextMonthDay(now.Date, mo, d, allowNextYear: true);
            return date.HasValue ? new DateCandidate(m.Index, m.Length, date.Value, null, TodoRepeat.None) : null;
        });
        AddMatch(NextMonthDayRegex.Match(text), m =>
        {
            if (!TryInt(m.Groups["d"].Value, out int d)) return null;
            var first = new DateTime(now.Year, now.Month, 1).AddMonths(1);
            int dim = DateTime.DaysInMonth(first.Year, first.Month);
            if (d < 1 || d > dim) return null;
            return new DateCandidate(m.Index, m.Length, new DateTime(first.Year, first.Month, d), null, TodoRepeat.None);
        });
        AddMatch(DaysAfterRegex.Match(text), m =>
        {
            if (!TryInt(m.Groups["n"].Value, out int n) || n < 0 || n > 3650) return null;
            return new DateCandidate(m.Index, m.Length, now.Date.AddDays(n), null, TodoRepeat.None);
        });
        AddMatch(NamedDayRegex.Match(text), m =>
        {
            string token = m.Value;
            DateTime date = now.Date;
            TimeSpan? defaultTime = null;
            if (token.StartsWith("大后天")) date = now.Date.AddDays(3);
            else if (token.StartsWith("后天")) date = now.Date.AddDays(2);
            else if (token.StartsWith("明天") || token.StartsWith("明日")) date = now.Date.AddDays(1);
            else if (token.StartsWith("明晚")) { date = now.Date.AddDays(1); defaultTime = new TimeSpan(20, 0, 0); }
            else if (token.StartsWith("明早") || token.StartsWith("明晨")) { date = now.Date.AddDays(1); defaultTime = new TimeSpan(9, 0, 0); }
            else if (token.StartsWith("今晚")) defaultTime = new TimeSpan(20, 0, 0);
            else if (token.StartsWith("今早") || token.StartsWith("今晨")) defaultTime = new TimeSpan(9, 0, 0);
            return new DateCandidate(m.Index, m.Length, date, defaultTime, TodoRepeat.None);
        });
        AddMatch(WeekdayRegex.Match(text), m =>
        {
            if (!TryWeekday(m.Groups["wd"].Value, out int wd)) return null;
            string prefix = m.Groups["wk"].Value;
            var date = ResolveWeekday(now.Date, wd, prefix);
            return new DateCandidate(m.Index, m.Length, date, null, TodoRepeat.None);
        });

        if (candidates.Count == 0) return null;
        return candidates.OrderBy(c => c.Start).ThenByDescending(c => c.Length).First();
    }

    private static string CleanTitle(string text)
    {
        string s = Regex.Replace(text, @"\s+", " ").Trim();
        s = Regex.Replace(s, @"^[,，、;；:：\-–—]+", "").Trim();
        s = Regex.Replace(s, @"[,，、;；:：\-–—]+$", "").Trim();
        return s;
    }

    private static string RemoveSpans(string text, IEnumerable<Span> spans)
    {
        var ordered = spans.Where(s => s.Start >= 0 && s.Length > 0 && s.Start + s.Length <= text.Length)
            .OrderByDescending(s => s.Start).ToList();
        var sb = new StringBuilder(text);
        int lastStart = int.MaxValue;
        foreach (var sp in ordered)
        {
            if (sp.Start + sp.Length > lastStart) continue; // 防止重叠删除
            sb.Remove(sp.Start, sp.Length);
            lastStart = sp.Start;
        }
        return sb.ToString();
    }

    private static bool TryInt(string? s, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim();
        if (int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value)) return true;
        // 中文数字：支持零〇一二两三四五六七八九十，足够覆盖 0~99
        int ten = 0;
        int total = 0;
        int current = -1;
        foreach (char ch in s)
        {
            int digit = ch switch
            {
                '零' or '〇' => 0,
                '一' => 1,
                '二' or '两' => 2,
                '三' => 3,
                '四' => 4,
                '五' => 5,
                '六' => 6,
                '七' => 7,
                '八' => 8,
                '九' => 9,
                _ => -1,
            };
            if (digit >= 0) { current = digit; continue; }
            if (ch == '十')
            {
                ten = current < 0 ? 1 : current;
                total += ten * 10;
                current = -1;
                continue;
            }
            return false;
        }
        if (current >= 0) total += current;
        value = total;
        return true;
    }

    private static bool TryWeekday(string token, out int isoDay)
    {
        isoDay = 0;
        switch (token)
        {
            case "一" or "1": isoDay = 1; break;
            case "二" or "2": isoDay = 2; break;
            case "三" or "3": isoDay = 3; break;
            case "四" or "4": isoDay = 4; break;
            case "五" or "5": isoDay = 5; break;
            case "六" or "6": isoDay = 6; break;
            case "日" or "天" or "7": isoDay = 7; break;
            default: return false;
        }
        return true;
    }

    private static int IsoDow(DateTime d) => d.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)d.DayOfWeek;

    private static DateTime NextOrTodayWeekday(DateTime today, int targetIso)
    {
        int cur = IsoDow(today);
        int diff = (targetIso - cur + 7) % 7;
        return today.AddDays(diff);
    }

    private static DateTime ResolveWeekday(DateTime today, int targetIso, string prefix)
    {
        int cur = IsoDow(today);
        if (prefix == "下")
        {
            int nextMondayOffset = 8 - cur;
            return today.AddDays(nextMondayOffset + targetIso - 1);
        }
        if (prefix == "下下")
        {
            int nextMondayOffset = 8 - cur;
            return today.AddDays(nextMondayOffset + 7 + targetIso - 1);
        }
        return NextOrTodayWeekday(today, targetIso);
    }

    private static bool TryDate(int y, int m, int d, out DateTime date)
    {
        date = default;
        if (y < 1900 || y > 2200 || m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(y, m)) return false;
        date = new DateTime(y, m, d);
        return true;
    }

    private static DateTime? NextMonthDay(DateTime today, int month, int day, bool allowNextYear)
    {
        if (month < 1 || month > 12 || day < 1 || day > 31) return null;
        for (int addYear = 0; addYear <= (allowNextYear ? 1 : 0); addYear++)
        {
            int y = today.Year + addYear;
            if (day > DateTime.DaysInMonth(y, month)) continue;
            var candidate = new DateTime(y, month, day);
            if (candidate >= today) return candidate;
        }
        return null;
    }

    private static DateTime NextMonthly(DateTime today, int day)
    {
        var monthFirst = new DateTime(today.Year, today.Month, 1);
        for (int i = 0; i < 24; i++)
        {
            var m = monthFirst.AddMonths(i);
            int dim = DateTime.DaysInMonth(m.Year, m.Month);
            if (day > dim) continue;
            var candidate = new DateTime(m.Year, m.Month, day);
            if (candidate >= today) return candidate;
        }
        return today;
    }

    private static DateTime NextYearly(DateTime today, int month, int day)
    {
        for (int add = 0; add <= 4; add++)
        {
            int y = today.Year + add;
            if (month < 1 || month > 12) continue;
            if (day > DateTime.DaysInMonth(y, month)) continue;
            var candidate = new DateTime(y, month, day);
            if (candidate >= today) return candidate;
        }
        return today;
    }

    private static bool TryReadTime(Match m, out int hour, out int minute, out string period)
    {
        hour = 0; minute = 0;
        period = m.Groups["period"].Success ? m.Groups["period"].Value : "";
        string ampm = m.Groups["ampm"].Success ? m.Groups["ampm"].Value.ToLowerInvariant() : "";

        if (m.Groups["h1"].Success)
        {
            if (!TryInt(m.Groups["h1"].Value, out hour)) return false;
            string tail = m.Groups["half"].Value;
            if (tail == "半") minute = 30;
            else if (tail == "一刻") minute = 15;
            else if (tail == "三刻") minute = 45;
            else if (m.Groups["m1"].Success)
            {
                if (!TryInt(m.Groups["m1"].Value, out minute)) return false;
            }
            else minute = 0;
        }
        else if (m.Groups["h2"].Success)
        {
            if (!int.TryParse(m.Groups["h2"].Value, out hour) || !int.TryParse(m.Groups["m2"].Value, out minute)) return false;
        }
        else if (m.Groups["h3"].Success)
        {
            if (!int.TryParse(m.Groups["h3"].Value, out hour)) return false;
            minute = 0;
            if (ampm == "pm") period = "pm";
            else if (ampm == "am") period = "am";
        }
        else return false;

        if (ampm.Length > 0) period = ampm;
        if (minute < 0 || minute > 59) return false;
        if (hour < 0 || hour > 23) return false;
        return true;
    }

    private static void ApplyTimePeriod(ref int hour, string period, Match timeMatch)
    {
        if (hour > 23) hour = 0;
        switch (period)
        {
            case "am":
                if (hour == 12) hour = 0;
                break;
            case "pm":
                if (hour < 12) hour += 12;
                break;
            case "上午" or "早上" or "早晨" or "清晨":
                if (hour == 12) hour = 0;
                break;
            case "凌晨":
                if (hour == 12) hour = 0;
                break;
            case "中午":
                if (hour >= 1 && hour <= 5) hour += 12;
                break;
            case "下午" or "傍晚" or "晚上" or "夜里" or "晚间":
                if (hour == 12) hour = 0;
                else if (hour < 12) hour += 12;
                break;
        }
        if (hour > 23) hour = 0;
    }

    /// <summary>编辑面板里的日期输入：支持 2026-12-25、12月25日、12/25、今天/明天/后天。</summary>
    public static bool TryParseEditorDate(string? text, DateTime now, out DateTime date)
    {
        date = default;
        string s = (text ?? "").Trim();
        if (s.Length == 0) return false;
        string[] words = { "今天", "今日", "明天", "明日", "后天", "大后天" };
        int wi = Array.IndexOf(words, s);
        if (wi >= 0)
        {
            int add = wi switch { 0 or 1 => 0, 2 or 3 => 1, 4 => 2, _ => 3 };
            date = now.Date.AddDays(add);
            return true;
        }

        string[] formats = { "yyyy-MM-dd", "yyyy-M-d", "yyyy/M/d", "yyyy/MM/dd", "yyyy.M.d", "yyyy.MM.dd" };
        if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            date = dt.Date;
            return true;
        }

        var cn = CnMonthDayRegex.Match(s);
        if (cn.Success && cn.Index == 0 && cn.Length == s.Length
            && TryInt(cn.Groups["m"].Value, out int mo) && TryInt(cn.Groups["d"].Value, out int d))
        {
            var candidate = NextMonthDay(now.Date, mo, d, allowNextYear: true);
            if (candidate.HasValue) { date = candidate.Value; return true; }
            return false;
        }

        var slash = SlashDateRegex.Match(s);
        if (slash.Success && slash.Index == 0 && slash.Length == s.Length
            && TryInt(slash.Groups["m"].Value, out int mo2) && TryInt(slash.Groups["d"].Value, out int d2))
        {
            var candidate = NextMonthDay(now.Date, mo2, d2, allowNextYear: true);
            if (candidate.HasValue) { date = candidate.Value; return true; }
        }
        return false;
    }

    /// <summary>编辑面板里的时间输入：留空表示全天；支持 15:30、9:05、下午3点半。</summary>
    public static bool TryParseEditorTime(string? text, out int hour, out int minute, out bool hasTime)
    {
        hour = 0; minute = 0; hasTime = false;
        string s = (text ?? "").Trim();
        if (s.Length == 0) return true;
        var m = TimeRegex.Match(s);
        if (!m.Success || m.Index != 0 || m.Length != s.Length) return false;
        if (!TryReadTime(m, out hour, out minute, out string period)) return false;
        ApplyTimePeriod(ref hour, period, m);
        if (hour < 0 || hour > 23 || minute < 0 || minute > 59) return false;
        hasTime = true;
        return true;
    }
}

public sealed record TodoSection(string Key, string Title, string Hint, bool IsOverdue, bool IsCompleted, List<TodoItem> Items);

public static class TodoRules
{
    public const string ViewInbox = "smart:inbox";
    public const string ViewToday = "smart:today";
    public const string ViewNext7 = "smart:next7";
    public const string ViewAll = "smart:all";
    public const string ViewCompleted = "smart:completed";
    public static string ListViewKey(string listId) => "list:" + listId;
    public static bool IsSmartViewKey(string? key) => !string.IsNullOrEmpty(key) && key.StartsWith("smart:", StringComparison.OrdinalIgnoreCase);
    public static string? ListIdFromViewKey(string? key)
        => !string.IsNullOrEmpty(key) && key.StartsWith("list:", StringComparison.OrdinalIgnoreCase) ? key.Substring(5) : null;

    public static DateTime ComputeReminder(DateTime due, bool hasDueTime)
        => hasDueTime ? due : due.Date.AddHours(9);

    public static TodoItem BuildFromParse(TodoParseResult parsed, string? selectedListId, string? note, TodoPriority manualPriority, DateTime now)
    {
        string listId = !string.IsNullOrWhiteSpace(parsed.ListId)
            ? parsed.ListId!
            : (!string.IsNullOrWhiteSpace(selectedListId) ? selectedListId! : TodoData.InboxListId);
        DateTime? due = parsed.DueAt;
        DateTime? reminder = due.HasValue ? ComputeReminder(due.Value, parsed.HasDueTime) : null;
        bool remind = reminder.HasValue && reminder.Value > now;
        return new TodoItem
        {
            Title = parsed.Title.Trim(),
            Note = (note ?? "").Trim(),
            ListId = listId,
            CreatedAt = now,
            UpdatedAt = now,
            DueAt = due,
            HasDueTime = due.HasValue && parsed.HasDueTime,
            Priority = parsed.Priority != TodoPriority.None ? parsed.Priority : manualPriority,
            Tags = parsed.Tags.ToList(),
            Repeat = parsed.Repeat,
            ReminderEnabled = remind,
            ReminderAt = remind ? reminder : null,
            ReminderNotified = false,
        };
    }

    public static List<string> SearchTerms(string? query)
        => (query ?? "").Trim().Split(new[] { ' ', '\t', '\r', '\n', '，', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length > 0).Distinct().ToList();

    public static IEnumerable<TodoItem> Filter(TodoData data, string viewKey, string? query, DateTime now)
    {
        IEnumerable<TodoItem> src;
        string? listId = ListIdFromViewKey(viewKey);
        if (string.Equals(viewKey, ViewCompleted, StringComparison.OrdinalIgnoreCase))
        {
            src = data.Items.Where(i => i.CompletedAt.HasValue)
                .OrderByDescending(i => i.CompletedAt!.Value).ThenByDescending(i => i.CreatedAt);
        }
        else if (listId != null)
        {
            src = data.Items.Where(i => !i.CompletedAt.HasValue && string.Equals(i.ListId, listId, StringComparison.OrdinalIgnoreCase));
        }
        else if (string.Equals(viewKey, ViewInbox, StringComparison.OrdinalIgnoreCase))
        {
            src = data.Items.Where(i => !i.CompletedAt.HasValue && string.Equals(i.ListId, TodoData.InboxListId, StringComparison.OrdinalIgnoreCase));
        }
        else if (string.Equals(viewKey, ViewToday, StringComparison.OrdinalIgnoreCase))
        {
            src = data.Items.Where(i => !i.CompletedAt.HasValue && i.DueAt.HasValue && i.DueAt.Value.Date <= now.Date);
        }
        else if (string.Equals(viewKey, ViewNext7, StringComparison.OrdinalIgnoreCase))
        {
            var end = now.Date.AddDays(6);
            src = data.Items.Where(i => !i.CompletedAt.HasValue && i.DueAt.HasValue && i.DueAt.Value.Date >= now.Date && i.DueAt.Value.Date <= end);
        }
        else
        {
            src = data.Items.Where(i => !i.CompletedAt.HasValue);
        }

        var terms = SearchTerms(query);
        if (terms.Count > 0)
        {
            var listNames = data.Lists.ToDictionary(l => l.Id, l => l.Name ?? "", StringComparer.OrdinalIgnoreCase);
            src = src.Where(i =>
            {
                string listName = listNames.TryGetValue(i.ListId, out var n) ? n : "";
                string hay = $"{i.Title}\n{i.Note}\n{string.Join(" ", i.Tags)}\n{listName}".ToLowerInvariant();
                return terms.All(t => hay.Contains(t, StringComparison.Ordinal));
            });
        }

        if (string.Equals(viewKey, ViewCompleted, StringComparison.OrdinalIgnoreCase))
            return src.ToList();

        return src.OrderBy(i => i.DueAt?.Date ?? DateTime.MaxValue)
            .ThenBy(i => i.HasDueTime ? 1 : 0)
            .ThenBy(i => i.DueAt ?? DateTime.MaxValue)
            .ThenByDescending(i => (int)i.Priority)
            .ThenBy(i => i.CreatedAt)
            .ToList();
    }

    public static List<TodoSection> Group(TodoData data, IEnumerable<TodoItem> items, string viewKey, DateTime now)
    {
        var list = items.ToList();
        var sections = new List<TodoSection>();
        if (string.Equals(viewKey, ViewCompleted, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var g in list.GroupBy(i => i.CompletedAt!.Value.Date).OrderByDescending(g => g.Key))
            {
                string title = g.Key == now.Date ? "今天完成" : g.Key == now.Date.AddDays(-1) ? "昨天完成" : FormatDate(g.Key, now, withWeekday: false) + "完成";
                sections.Add(new TodoSection("done:" + g.Key.ToString("yyyyMMdd"), title, $"{g.Count()} 项", false, true, g.OrderByDescending(i => i.CompletedAt).ToList()));
            }
            return sections;
        }

        var overdue = new List<TodoItem>();
        var today = new List<TodoItem>();
        var tomorrow = new List<TodoItem>();
        var future = new SortedDictionary<DateTime, List<TodoItem>>();
        var noDate = new List<TodoItem>();

        foreach (var item in list)
        {
            if (!item.DueAt.HasValue) { noDate.Add(item); continue; }
            DateTime d = item.DueAt.Value.Date;
            if (d < now.Date) overdue.Add(item);
            else if (d == now.Date) today.Add(item);
            else if (d == now.Date.AddDays(1)) tomorrow.Add(item);
            else
            {
                if (!future.TryGetValue(d, out var bucket)) { bucket = new List<TodoItem>(); future[d] = bucket; }
                bucket.Add(item);
            }
        }

        if (overdue.Count > 0) sections.Add(new TodoSection("overdue", "已逾期", $"{overdue.Count} 项", true, false, overdue));
        if (today.Count > 0) sections.Add(new TodoSection("today", "今天", $"{today.Count} 项", false, false, today));
        if (tomorrow.Count > 0) sections.Add(new TodoSection("tomorrow", "明天", $"{tomorrow.Count} 项", false, false, tomorrow));
        foreach (var kv in future)
            sections.Add(new TodoSection("date:" + kv.Key.ToString("yyyyMMdd"), FormatDate(kv.Key, now, withWeekday: true), $"{kv.Value.Count} 项", false, false, kv.Value));
        if (noDate.Count > 0) sections.Add(new TodoSection("nodate", "未安排", $"{noDate.Count} 项", false, false, noDate));
        return sections;
    }

    public static int CountForView(TodoData data, string viewKey, DateTime now)
    {
        string? listId = ListIdFromViewKey(viewKey);
        if (string.Equals(viewKey, ViewCompleted, StringComparison.OrdinalIgnoreCase))
            return data.Items.Count(i => i.CompletedAt.HasValue);
        if (listId != null)
            return data.Items.Count(i => !i.CompletedAt.HasValue && string.Equals(i.ListId, listId, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(viewKey, ViewInbox, StringComparison.OrdinalIgnoreCase))
            return data.Items.Count(i => !i.CompletedAt.HasValue && string.Equals(i.ListId, TodoData.InboxListId, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(viewKey, ViewToday, StringComparison.OrdinalIgnoreCase))
            return data.Items.Count(i => !i.CompletedAt.HasValue && i.DueAt.HasValue && i.DueAt.Value.Date <= now.Date);
        if (string.Equals(viewKey, ViewNext7, StringComparison.OrdinalIgnoreCase))
        {
            var end = now.Date.AddDays(6);
            return data.Items.Count(i => !i.CompletedAt.HasValue && i.DueAt.HasValue && i.DueAt.Value.Date >= now.Date && i.DueAt.Value.Date <= end);
        }
        return data.Items.Count(i => !i.CompletedAt.HasValue);
    }

    public static DateTime AdvanceDue(DateTime due, bool hasTime, TodoRepeat repeat)
    {
        var d = new DateTime(due.Year, due.Month, due.Day, hasTime ? due.Hour : 0, hasTime ? due.Minute : 0, 0);
        switch (repeat)
        {
            case TodoRepeat.Daily:
                return d.AddDays(1);
            case TodoRepeat.Weekdays:
                do { d = d.AddDays(1); } while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
                return d;
            case TodoRepeat.Weekly:
                return d.AddDays(7);
            case TodoRepeat.Monthly:
                return d.AddMonths(1);
            case TodoRepeat.Yearly:
                return d.AddYears(1);
            default:
                return d;
        }
    }

    /// <summary>切换完成状态。完成重复任务时生成下一次待办（next 返回新实例）。</summary>
    public static TodoItem? ToggleComplete(TodoData data, string id, DateTime now, out TodoItem? next)
    {
        next = null;
        var item = data.Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
        if (item == null) return null;

        if (item.CompletedAt.HasValue)
        {
            item.CompletedAt = null;
            item.UpdatedAt = now;
            if (item.DueAt.HasValue && item.ReminderEnabled)
            {
                item.ReminderAt = ComputeReminder(item.DueAt.Value, item.HasDueTime);
                item.ReminderNotified = item.ReminderAt.HasValue && item.ReminderAt.Value <= now;
            }
            return item;
        }

        item.CompletedAt = now;
        item.UpdatedAt = now;

        if (item.Repeat != TodoRepeat.None && item.DueAt.HasValue)
        {
            var nextDue = AdvanceDue(item.DueAt.Value, item.HasDueTime, item.Repeat);
            var copy = item.Clone(newId: true);
            copy.DueAt = nextDue;
            copy.HasDueTime = item.HasDueTime;
            copy.CompletedAt = null;
            copy.CreatedAt = now;
            copy.UpdatedAt = now;
            copy.ReminderNotified = false;
            var rem = ComputeReminder(nextDue, copy.HasDueTime);
            copy.ReminderEnabled = item.ReminderEnabled && rem > now;
            copy.ReminderAt = copy.ReminderEnabled ? rem : null;
            data.Items.Add(copy);
            next = copy;
        }
        return item;
    }

    /// <summary>撤销刚刚完成的待办：恢复原任务，并移除重复任务自动生成的下一次。</summary>
    public static bool UndoComplete(TodoData data, string id, string? generatedNextId, DateTime now)
    {
        var item = data.Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
        if (item == null || !item.CompletedAt.HasValue) return false;

        if (!string.IsNullOrEmpty(generatedNextId))
        {
            var next = data.Items.FirstOrDefault(i => string.Equals(i.Id, generatedNextId, StringComparison.OrdinalIgnoreCase));
            if (next != null && !next.CompletedAt.HasValue) data.Items.Remove(next);
        }

        item.CompletedAt = null;
        item.UpdatedAt = now;
        if (item.DueAt.HasValue && item.ReminderEnabled)
        {
            item.ReminderAt = ComputeReminder(item.DueAt.Value, item.HasDueTime);
            item.ReminderNotified = item.ReminderAt.HasValue && item.ReminderAt.Value <= now;
        }
        return true;
    }

    public static List<TodoItem> TakeDueReminders(TodoData data, DateTime now)
    {
        var due = data.Items.Where(i => !i.CompletedAt.HasValue && i.ReminderEnabled && i.ReminderAt.HasValue && !i.ReminderNotified && i.ReminderAt.Value <= now)
            .OrderBy(i => i.ReminderAt!.Value).ToList();
        foreach (var item in due) item.ReminderNotified = true;
        return due;
    }

    public static TodoItem? FindItem(TodoData data, string id)
        => data.Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

    public static TodoList? FindList(TodoData data, string? id)
        => data.Lists.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    public static string ListName(TodoData data, string? listId)
        => FindList(data, listId)?.Name ?? "收集箱";

    public static string FormatDate(DateTime date, DateTime now, bool withWeekday)
    {
        string md = date.Year == now.Year ? $"{date.Month}月{date.Day}日" : $"{date.Year}年{date.Month}月{date.Day}日";
        if (!withWeekday) return md;
        string[] week = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
        return md + " " + week[(int)date.DayOfWeek];
    }

    public static string DueLabel(TodoItem item, DateTime now, out bool overdue)
    {
        overdue = false;
        if (!item.DueAt.HasValue) return "未安排";
        var d = item.DueAt.Value;
        string datePart;
        if (d.Date < now.Date) { overdue = true; datePart = "已逾期 · " + (d.Year == now.Year ? $"{d.Month}月{d.Day}日" : $"{d.Year}/{d.Month}/{d.Day}"); }
        else if (d.Date == now.Date) datePart = "今天";
        else if (d.Date == now.Date.AddDays(1)) datePart = "明天";
        else datePart = FormatDate(d.Date, now, withWeekday: true);
        if (item.HasDueTime) datePart += " " + d.ToString("HH:mm");
        return datePart;
    }

    public static string RepeatLabel(TodoRepeat repeat) => repeat switch
    {
        TodoRepeat.Daily => "每天",
        TodoRepeat.Weekdays => "工作日",
        TodoRepeat.Weekly => "每周",
        TodoRepeat.Monthly => "每月",
        TodoRepeat.Yearly => "每年",
        _ => "",
    };

    public static string PriorityLabel(TodoPriority p) => p switch
    {
        TodoPriority.High => "高",
        TodoPriority.Medium => "中",
        TodoPriority.Low => "低",
        _ => "无",
    };
}