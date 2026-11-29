using System.Text.RegularExpressions;
using SchoolMS.AI.Query;

namespace SchoolMS.AI.Understanding;

public sealed class ParsedDates
{
    /// <summary>No entry = no date asked; one = a period; several = periods to compare.</summary>
    public List<DateRange> Ranges { get; } = new();
    public List<string> Problems { get; } = new();
}

/// <summary>Reads dates and periods written in English or Hinglish: "pichle 7 din", "1 se 15 november", "april se june",
/// "01/10/2026 to 31/10/2026", "is mahine vs pichle mahine".</summary>
public static class DateRangeParser
{
    const string Month = @"january|february|march|april|may|june|july|august|september|october|november|december|janvari|janwari|farvari|farwari|aprail|joon|julai|agast|sitambar|aktubar|navambar|disambar|jan|feb|mar|apr|jun|jul|aug|sept|sep|oct|nov|dec";
    const string Ord = @"(?:st|nd|rd|th)?";
    static readonly DateTime Earliest = new(2000, 1, 1);

    sealed record Piece(int Index, int Length, DateTime From, DateTime To, string? Label, bool IsRange = false);

    static int MonthNo(string name) => name[..3] switch
    {
        "jan" => 1, "feb" or "far" => 2, "mar" => 3, "apr" => 4, "may" => 5, "jun" or "joo" => 6, "jul" => 7,
        "aug" or "aga" => 8, "sep" or "sit" => 9, "oct" or "akt" => 10, "nov" or "nav" => 11, _ => 12,
    };

    /// <param name="preferFuture">For schedules, birthdays and due dates "kal" means tomorrow and a bare month the coming one.</param>
    public static ParsedDates Parse(QuestionText q, DateTime today, bool preferFuture)
    {
        today = today.Date;
        var result = new ParsedDates();
        var pieces = new List<Piece>();

        void Find(string pattern, Func<Match, (DateTime From, DateTime To, string? Label)?> read)
        {
            foreach (var m in Regex.Matches(q.Rest, QuestionText.Bounded(pattern)).ToList())
            {
                (DateTime From, DateTime To, string? Label)? r;
                try { r = read(m); }
                catch (ArgumentOutOfRangeException) { result.Problems.Add($"'{m.Value.Trim()}' sahi date nahi hai."); q.Mark(m.Index, m.Length); continue; }
                if (r == null) continue;
                // "1 se 15 november" is already a complete range
                var isRange = r.Value.Label == null && r.Value.From != r.Value.To && Regex.IsMatch(m.Value, @"\d\s*(?:st|nd|rd|th)?\s*(?:se|to|-|–|and|aur)\s*\d");
                pieces.Add(new Piece(m.Index, m.Length, r.Value.From, r.Value.To, r.Value.Label, isRange));
                q.Mark(m.Index, m.Length);
            }
        }

        static int FullYear(string y) => y.Length == 2 ? 2000 + int.Parse(y) : int.Parse(y);

        int InferYear(int month, int day)
        {
            var candidate = new DateTime(today.Year, month, Math.Min(day, DateTime.DaysInMonth(today.Year, month)));
            if (preferFuture) return candidate < new DateTime(today.Year, today.Month, 1) ? today.Year + 1 : today.Year;
            return candidate > today ? today.Year - 1 : today.Year;
        }

        (DateTime, DateTime, string?) Day(int y, int m, int d) { var x = new DateTime(y, m, d); return (x, x, null); }

        // "1 se 15 november" / "1-15 nov 2026"
        Find($@"(\d{{1,2}}){Ord}\s*(?:se|to|-|–|and|aur)\s*(\d{{1,2}}){Ord}\s*(?:of\s+)?({Month})(?:\s+(\d{{4}}))?", m =>
        {
            int mo = MonthNo(m.Groups[3].Value), a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value);
            var y = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : InferYear(mo, a);
            return (new DateTime(y, mo, a), new DateTime(y, mo, b), null);
        });
        Find(@"(20\d\d)[-/](\d{1,2})[-/](\d{1,2})", m => Day(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)));
        Find(@"(\d{1,2})[-/.](\d{1,2})[-/.](\d{4}|\d{2})", m => Day(FullYear(m.Groups[3].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[1].Value)));
        Find($@"(\d{{1,2}}){Ord}\s*(?:of\s+)?({Month})(?:\s*,?\s*(20\d\d))?", m =>
        {
            int d = int.Parse(m.Groups[1].Value), mo = MonthNo(m.Groups[2].Value);
            return Day(m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : InferYear(mo, d), mo, d);
        });
        Find($@"({Month})\s+(\d{{1,2}}){Ord}(?:\s*,?\s*(20\d\d))?", m =>
        {
            int d = int.Parse(m.Groups[2].Value), mo = MonthNo(m.Groups[1].Value);
            return Day(m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : InferYear(mo, d), mo, d);
        });
        Find($@"({Month})(?:\s*,?\s*(20\d\d))?", m =>
        {
            var mo = MonthNo(m.Groups[1].Value);
            var y = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : InferYear(mo, 1);
            return (new DateTime(y, mo, 1), new DateTime(y, mo, DateTime.DaysInMonth(y, mo)), null);
        });
        // "1/11 se 15/11" (only in a range, so that "24/7" is left alone)
        Find(@"(\d{1,2})/(\d{1,2})(?=\s*(?:se|to|tak|-))|(?<=(?:se|to|-|from)\s*)(\d{1,2})/(\d{1,2})", m =>
        {
            var d = int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[3].Value);
            var mo = int.Parse(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[4].Value);
            if (mo is < 1 or > 12) return null;
            return Day(InferYear(mo, d), mo, d);
        });
        Find(@"(\d{1,2})\s*(?:tarikh|tareekh|tarik)", m => Day(today.Year, today.Month, int.Parse(m.Groups[1].Value)));

        // ── relative periods ─────────────────────────────────────────────
        const string Prev = @"(?:last|past|previous|pichle|pichhle|pichla|pichhla|pichli|gaye|beete)";
        const string This = @"(?:this|current|is|iss|isi|chalu|es)";
        const string Next = @"(?:next|coming|agle|agla|agli|aane\s*wale)";
        const string Days = @"(?:days?|din|dino|dinon)";
        const string Weeks = @"(?:weeks?|hafte|hafta|haftey|saptah)";
        const string Months = @"(?:months?|mahine|mahina|mahino|mahinon|maheene)";
        const string Years = @"(?:years?|saal|sal|varsh)";

        DateTime Monday(DateTime d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
        DateTime First(DateTime d) => new(d.Year, d.Month, 1);
        DateTime Last(DateTime d) => First(d).AddMonths(1).AddDays(-1);
        (DateTime, DateTime, string?) R(DateTime a, DateTime b, string label) => (a, b, label);

        Find($@"(?:{Prev}\s+)?(\d{{1,3}})\s*(?:{Days})(?:\s+(?:me|mein|ka|ke|ki))?|{Prev}\s+(\d{{1,3}})\s*(?:{Days})", m =>
        {
            var n = int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
            return n is < 1 or > 999 ? null : R(today.AddDays(1 - n), today, $"Pichle {n} din");
        });
        Find($@"{Next}\s+(\d{{1,3}})\s*{Days}", m => { var n = int.Parse(m.Groups[1].Value); return R(today, today.AddDays(n - 1), $"Agle {n} din"); });
        Find($@"(?:{Prev}\s+)?(\d{{1,2}})\s*{Weeks}", m => { var n = int.Parse(m.Groups[1].Value); return n < 1 ? null : R(today.AddDays(1 - 7 * n), today, $"Pichle {n} hafte"); });
        Find($@"(?:{Prev}\s+)?(\d{{1,2}})\s*{Months}", m => { var n = int.Parse(m.Groups[1].Value); return n < 1 ? null : R(today.AddMonths(-n).AddDays(1), today, $"Pichle {n} mahine"); });
        Find($@"(?:{Prev}\s+)?(\d)\s*{Years}", m => { var n = int.Parse(m.Groups[1].Value); return n < 1 ? null : R(today.AddYears(-n).AddDays(1), today, $"Pichle {n} saal"); });

        Find($@"{This}\s+(?:financial\s+year|fy)|financial\s+year|fy", _ =>
        {
            var y = today.Month >= 4 ? today.Year : today.Year - 1;
            return R(new DateTime(y, 4, 1), new DateTime(y + 1, 3, 31), "Financial year");
        });
        Find($@"{Prev}\s+(?:financial\s+year|fy)", _ =>
        {
            var y = (today.Month >= 4 ? today.Year : today.Year - 1) - 1;
            return R(new DateTime(y, 4, 1), new DateTime(y + 1, 3, 31), "Pichla financial year");
        });
        Find($@"({This}|{Prev})\s+(?:quarter|timahi)", m =>
        {
            var start = new DateTime(today.Year, (today.Month - 1) / 3 * 3 + 1, 1);
            if (Regex.IsMatch(m.Groups[1].Value, "^" + Prev + "$")) start = start.AddMonths(-3);
            return R(start, start.AddMonths(3).AddDays(-1), "Quarter");
        });
        Find($@"{This}\s+{Weeks}", _ => R(Monday(today), Monday(today).AddDays(6), "Is hafte"));
        Find($@"{Prev}\s+{Weeks}", _ => R(Monday(today).AddDays(-7), Monday(today).AddDays(-1), "Pichle hafte"));
        Find($@"{Next}\s+{Weeks}", _ => R(Monday(today).AddDays(7), Monday(today).AddDays(13), "Agle hafte"));
        Find($@"{This}\s+{Months}", _ => R(First(today), Last(today), "Is mahine"));
        Find($@"{Prev}\s+{Months}", _ => R(First(today).AddMonths(-1), First(today).AddDays(-1), "Pichle mahine"));
        Find($@"{Next}\s+{Months}", _ => R(First(today).AddMonths(1), Last(today.AddMonths(1)), "Agle mahine"));
        Find($@"{This}\s+{Years}", _ => R(new DateTime(today.Year, 1, 1), new DateTime(today.Year, 12, 31), "Is saal"));
        Find($@"{Prev}\s+{Years}", _ => R(new DateTime(today.Year - 1, 1, 1), new DateTime(today.Year - 1, 12, 31), "Pichle saal"));

        Find(@"day\s+before\s+yesterday", _ => R(today.AddDays(-2), today.AddDays(-2), "Parso"));
        Find(@"parso|parson", _ => { var d = today.AddDays(preferFuture ? 2 : -2); return R(d, d, "Parso"); });
        Find(@"aaj|today|todays|aj|aajka", _ => R(today, today, "Aaj"));
        Find(@"yesterday|beeta\s+kal", _ => R(today.AddDays(-1), today.AddDays(-1), "Kal (beeta)"));
        Find(@"tomorrow|aane\s+wala\s+kal", _ => R(today.AddDays(1), today.AddDays(1), "Kal (aane wala)"));
        Find(@"kal", _ => { var d = today.AddDays(preferFuture ? 1 : -1); return R(d, d, preferFuture ? "Kal (aane wala)" : "Kal (beeta)"); });
        // a lone year - but "2025 se jyada" / "above 2025" is an amount
        Find(@"(?<!(?:above|below|over|under|than|₹|rs)\s*)(?:in\s+|year\s+|saal\s+)?(20[2-4]\d)(?!\s*(?:se\s+(?:jyada|zyada|kam|adhik)|rs|rupaye|rupees))", m =>
        {
            var y = int.Parse(m.Groups[1].Value);
            return R(new DateTime(y, 1, 1), new DateTime(y, 12, 31), $"Saal {y}");
        });

        // ── join pieces: "A se B tak", "from A to B", "A aur B" (compare) ─────
        pieces = pieces.OrderBy(p => p.Index).ToList();
        var joined = new List<Piece>();
        foreach (var p in pieces)
        {
            if (joined.Count > 0)
            {
                var prev = joined[^1];
                var start = prev.Index + prev.Length;
                var gap = p.Index >= start ? q.Full[start..p.Index].Trim() : "x";
                var between = Regex.IsMatch(q.Full[..prev.Index], @"(between|beech)\s*$") || q.Has(@"ke\s+(beech|bich)|between");
                if (Regex.IsMatch(gap, @"^(se|to|-|–|till|until|se\s+lekar|se\s+leke|lekar|se\s+le\s+kar)$") || (between && gap is "and" or "aur" or "&"))
                {
                    var to = p.To;
                    // "december se february" without years runs across the new year
                    if (to < prev.From) to = to.AddYears(1);
                    joined[^1] = new Piece(prev.Index, p.Index + p.Length - prev.Index, prev.From, to, null, true);
                    q.Mark(start, p.Index - start);
                    continue;
                }
            }
            joined.Add(p);
        }

        // open-ended: "1 november se ab tak", "since october", "15 nov se pehle"
        for (int i = 0; i < joined.Count; i++)
        {
            var p = joined[i];
            var before = q.Full[..p.Index].TrimEnd();
            var afterStart = p.Index + p.Length;
            var tail = new Regex(@"^\s*(se\s+(ab|aaj|abhi)\s+tak|se\s+lekar\s+(ab|aaj)\s+tak|ke\s+baad|onwards|se\s+abtak)");
            var t = tail.Match(q.Full[afterStart..]);
            if (t.Success || Regex.IsMatch(before, @"(since|after)$"))
            {
                var after = t.Success && t.Value.Contains("baad") || before.EndsWith("after", StringComparison.Ordinal);
                var from = after ? p.To.AddDays(1) : p.From;
                joined[i] = p with { From = from, To = from > today ? from.AddYears(1) : today, Label = null };
                if (t.Success) { q.Mark(afterStart + t.Index, t.Length); q.Take(@"ab\s+tak|aaj\s+tak|abtak"); }
                else q.Take(@"since|after");
                continue;
            }
            var b = Regex.Match(q.Full[afterStart..], @"^\s*(se\s+pehle|se\s+pahle|tak)(?![\p{L}])");
            // "1 se 15 november tak" simply closes the range
            if (p.IsRange) { if (b.Success && b.Value.Trim() == "tak") q.Mark(afterStart + b.Index, b.Length); continue; }
            if (Regex.IsMatch(before, @"(before|till|until|upto|up\s+to)$") || (b.Success && joined.Count == 1 && !Regex.IsMatch(before, @"(se|from|to)$")))
            {
                var strictly = before.EndsWith("before", StringComparison.Ordinal) || (b.Success && b.Value.Contains("pehle")) || (b.Success && b.Value.Contains("pahle"));
                var to = strictly ? p.From.AddDays(-1) : p.To;
                if (b.Success && b.Value.Trim() == "tak" && p.Label != null) continue;      // "aaj tak ka" keeps its meaning below
                joined[i] = p with { From = Earliest, To = to, Label = null };
                if (b.Success) q.Mark(afterStart + b.Index, b.Length);
                q.Take(@"before|till|until|upto|up\s+to");
            }
        }

        // "ab tak" / "aaj tak" on their own mean everything so far
        if (q.Has(@"(ab|abhi|aaj)\s+tak|abtak|till\s+(date|now|today)|so\s+far") && (joined.Count == 0 || (joined.Count == 1 && joined[0].Label == "Aaj" && q.Has(@"aaj\s+tak|till\s+today"))))
        {
            joined.Clear();
            q.Take(@"(ab|abhi|aaj)\s+tak|abtak|till\s+(date|now|today)|so\s+far");
        }

        q.TakeAll(@"from|between|beech|bich");
        foreach (var p in joined) result.Ranges.Add(new DateRange(p.From, p.To, p.Label));
        return result;
    }
}
