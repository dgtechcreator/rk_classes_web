using System.Text;
using System.Text.RegularExpressions;
using SchoolMS.AI.Semantic;

namespace SchoolMS.AI.Query;

/// <summary>The request named something the catalog does not have, or a value of the wrong kind.</summary>
public sealed class QueryRejectedException(string message) : Exception(message);

/// <summary>A user's rights: administrators see everything, others only the datasets of their modules.</summary>
public sealed class UserScope
{
    public bool IsAdmin { get; init; }
    public Func<string, bool> Has { get; init; } = _ => false;
    public bool Allows(IReadOnlyCollection<string> rights) => IsAdmin || rights.Any(Has);
    public bool CanSee(Dataset d) => Allows(d.Rights);
    public bool CanSee(Field f) => f.Rights.Length == 0 || Allows(f.Rights);
    public static UserScope Admin { get; } = new() { IsAdmin = true };
}

public sealed record ResultColumn(string Key, string Label, FieldType Type);

public sealed record SqlText(string Text, Dictionary<string, object> Parameters);

public sealed class CompiledQuery
{
    public required Dataset Dataset { get; init; }
    public required SqlText Rows { get; init; }
    /// <summary>One row: "__rows" (rows without the limit) and the measures over everything that matched.</summary>
    public required SqlText Summary { get; init; }
    public required List<ResultColumn> Columns { get; init; }
    /// <summary>Columns selected only so names can be formatted / rows kept apart.</summary>
    public required HashSet<string> HiddenColumns { get; init; }
    public required List<Metric> Metrics { get; init; }
    public required List<string> Groups { get; init; }
    public required int Limit { get; init; }
}

/// <summary>Turns a validated <see cref="QuerySpec"/> into parameterised, read-only T-SQL.</summary>
public static class SqlCompiler
{
    public static readonly string[] TimeGroups = { "day", "week", "month", "year" };
    const int MaxFilterValues = 500;

    public static CompiledQuery Compile(QuerySpec spec, UserScope user, int rowLimit)
    {
        var ds = SchoolCatalog.Find(spec.Dataset) ?? throw new QueryRejectedException($"Report '{spec.Dataset}' maujood nahi hai.");
        if (!user.CanSee(ds)) throw new QueryRejectedException($"Aapke login ko '{ds.Title}' dekhne ka right nahi hai.");

        var parameters = new Dictionary<string, object>();
        string Add(object value)
        {
            var name = "@p" + parameters.Count;
            parameters[name] = value;
            return name;
        }

        var source = ds.Source(spec, Add);

        // ── WHERE ────────────────────────────────────────────────────────────
        var where = new List<string>();
        foreach (var d in ds.Defaults)
        {
            if (spec.RemovedDefaults.Contains(d.Key)) continue;
            if (spec.Filters.Any(f => Same(f.Field, d.Field) || d.OverriddenBy.Any(o => Same(f.Field, o)))) continue;
            where.Add($"[{d.Field}] = {Add(d.Value)}");
        }
        foreach (var f in spec.Filters)
        {
            var field = ds.Field(f.Field) ?? throw new QueryRejectedException($"'{ds.Title}' me '{f.Field}' naam ka column nahi hai.");
            if (!user.CanSee(field)) throw new QueryRejectedException($"'{field.Label}' dekhne ka right nahi hai.");
            if (ds.Key == "rankings" && field.Key is "subject" or "academic_year")
            {
                // applied inside the source, which understands only "is" / "is one of"
                if (f.Op is not ("eq" or "in")) throw new QueryRejectedException($"Ranking me '{field.Label}' sirf ek value se filter hota hai.");
                continue;
            }
            where.Add(Condition(field, f, Add));
        }
        if (spec.DateRange != null && !ds.DateHandledBySource)
        {
            if (ds.DateField == null) throw new QueryRejectedException($"'{ds.Title}' par date filter nahi lagta.");
            where.Add($"[{ds.DateField}] >= {Add(spec.DateRange.From)} AND [{ds.DateField}] < {Add(spec.DateRange.To.AddDays(1))}");
        }
        if (spec.Compare.Count > 0)
        {
            if (ds.DateField == null) throw new QueryRejectedException($"'{ds.Title}' me periods compare nahi ho sakte.");
            where.Add("(" + string.Join(" OR ", spec.Compare.Take(6).Select(r =>
                $"([{ds.DateField}] >= {Add(r.From)} AND [{ds.DateField}] < {Add(r.To.AddDays(1))})")) + ")");
        }
        var whereSql = where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where.Select(w => "(" + w + ")"));

        // ── Measures ─────────────────────────────────────────────────────────
        var metricKeys = spec.Metrics.Count > 0 ? spec.Metrics : ds.DefaultMetrics.ToList();
        var metrics = metricKeys.Select(k => ds.Metric(k) ?? throw new QueryRejectedException($"'{ds.Title}' me '{k}' naam ka measure nahi hai."))
            .Distinct().ToList();
        var having = new List<string>();
        foreach (var h in spec.Having)
        {
            var m = ds.Metric(h.Metric) ?? throw new QueryRejectedException($"'{h.Metric}' naam ka measure nahi hai.");
            if (!metrics.Contains(m)) metrics.Add(m);
            having.Add($"{m.Sql} {Comparison(h.Op)} {Add(h.Value)}");
        }

        var limit = Math.Clamp(spec.Limit ?? rowLimit, 1, rowLimit);
        var columns = new List<ResultColumn>();
        var hidden = new HashSet<string>();
        var rows = new StringBuilder();
        var summary = new StringBuilder();
        var groups = spec.GroupBy.Select(g => g.ToLowerInvariant()).Distinct().ToList();
        if (spec.Compare.Count > 0) { groups.Remove("period"); groups.Insert(0, "period"); }
        else if (groups.Contains("period")) throw new QueryRejectedException("Compare ke liye do periods chahiye.");
        if (having.Count > 0 && groups.Count == 0) throw new QueryRejectedException("Is condition ke liye group (jaise student wise) chahiye.");
        if (groups.Count > 3) throw new QueryRejectedException("Ek report me zyada se zyada 3 level ki grouping ho sakti hai.");

        if (groups.Count > 0)
        {
            var select = new List<string>();
            var groupBy = new List<string>();
            var orderTime = new List<string>();
            foreach (var g in groups)
            {
                if (g == "period")
                {
                    var cases = string.Join(" ", spec.Compare.Take(6).Select((r, i) =>
                        $"WHEN [{ds.DateField}] >= {Add(r.From)} AND [{ds.DateField}] < {Add(r.To.AddDays(1))} THEN {i}"));
                    var expr = $"CASE {cases} END";
                    select.Add($"{expr} AS [period]"); groupBy.Add(expr); columns.Add(new("period", "Period", FieldType.Text));
                    orderTime.Add("[period]");
                }
                else if (TimeGroups.Contains(g))
                {
                    if (ds.DateField == null) throw new QueryRejectedException($"'{ds.Title}' me date wise grouping nahi ho sakti.");
                    var d = $"[{ds.DateField}]";
                    var expr = g switch
                    {
                        "day" => $"CAST({d} AS DATE)",
                        "week" => $"CAST(DATEADD(DAY, -(DATEDIFF(DAY, '19000101', {d}) % 7), {d}) AS DATE)",
                        "month" => $"DATEFROMPARTS(YEAR({d}), MONTH({d}), 1)",
                        _ => $"YEAR({d})",
                    };
                    select.Add($"{expr} AS [{g}]"); groupBy.Add(expr);
                    columns.Add(new(g, g == "day" ? "Date" : g == "week" ? "Week Of" : g == "month" ? "Month" : "Year", g == "year" ? FieldType.Text : FieldType.Date));
                    orderTime.Add($"[{g}]");
                }
                else
                {
                    var field = ds.Field(g) ?? throw new QueryRejectedException($"'{ds.Title}' me '{g}' wise report nahi ban sakti.");
                    if (!field.Groupable) throw new QueryRejectedException($"'{field.Label}' wise grouping nahi ho sakti.");
                    if (!user.CanSee(field)) throw new QueryRejectedException($"'{field.Label}' dekhne ka right nahi hai.");
                    foreach (var key in new[] { field.Key }.Concat(field.Companions))
                    {
                        if (columns.Any(c => c.Key == key)) continue;
                        var f = ds.Field(key)!;
                        select.Add($"[{key}]"); groupBy.Add($"[{key}]"); columns.Add(new(key, f.Label, f.Type));
                        if (key != field.Key) hidden.Add(key);
                    }
                }
            }
            select.AddRange(metrics.Select(m => $"{m.Sql} AS [{m.Key}]"));
            columns.AddRange(metrics.Select(m => new ResultColumn(m.Key, m.Label, m.Type)));

            // ORDER BY: the asked sort, else time ascending, else class order, else biggest first
            string order;
            var by = spec.Sort?.By?.ToLowerInvariant();
            var sortMetric = by == null ? null : metrics.FirstOrDefault(m => m.Key == by);
            if (sortMetric != null) order = $"{sortMetric.Sql} {(spec.Sort!.Desc ? "DESC" : "ASC")}";
            else if (by != null && groups.Contains(by)) order = GroupOrder(by, spec.Sort!.Desc);
            else if (orderTime.Count > 0) order = string.Join(", ", groups.Select(g => GroupOrder(g, false)));
            else if (groups[0] == "class") order = string.Join(", ", groups.Select(g => GroupOrder(g, false)));
            else order = $"{metrics[0].Sql} DESC";

            var grouped = $"FROM base{whereSql} GROUP BY {string.Join(", ", groupBy)}" +
                          (having.Count > 0 ? " HAVING " + string.Join(" AND ", having) : "");
            rows.Append($"WITH base AS ({source}) SELECT TOP ({limit}) {string.Join(", ", select)} {grouped} ORDER BY {order}");

            var totals = string.Join(", ", metrics.Select(m => $"{m.Sql} AS [{m.Key}]"));
            if (having.Count == 0)
                summary.Append($"WITH base AS ({source}) SELECT (SELECT COUNT(*) FROM (SELECT 1 AS x {grouped}) g) AS [__rows], {totals} FROM base{whereSql}");
            else
            {
                // With a condition on a measure the totals must cover only the groups that satisfy it.
                var sums = string.Join(", ", metrics.Select(m => m.Additive ? $"ISNULL(SUM([{m.Key}]), 0) AS [{m.Key}]" : $"NULL AS [{m.Key}]"));
                summary.Append($"WITH base AS ({source}) SELECT COUNT(*) AS [__rows], {sums} FROM (SELECT {string.Join(", ", metrics.Select(m => $"{m.Sql} AS [{m.Key}]"))} {grouped}) g");
            }
        }
        else
        {
            var wanted = ds.DetailColumns.ToList();
            // a column the user filtered or sorted on is worth seeing
            foreach (var extra in spec.Filters.Select(f => f.Field).Append(spec.Sort?.By ?? ""))
            {
                var f = ds.Field(extra);
                if (f is { Hidden: false } && !wanted.Contains(f.Key) && wanted.Count < 11
                    && f.Key is not ("student_status" or "current_year" or "academic_year")) wanted.Add(f.Key);
            }
            if (spec.DateRange != null && ds.Key == "fee_dues") wanted.Add("paid_in_period");
            var fields = wanted.Select(k => ds.Field(k)!).Where(f => user.CanSee(f)).ToList();
            var select = new List<string>();
            foreach (var f in fields)
            {
                select.Add($"[{f.Key}]");
                columns.Add(new(f.Key, f.Label, f.Type));
            }
            foreach (var c in fields.SelectMany(f => f.Companions).Distinct())
            {
                if (columns.Any(x => x.Key == c)) continue;
                var f = ds.Field(c)!;
                select.Add($"[{c}]"); columns.Add(new(c, f.Label, f.Type)); hidden.Add(c);
            }

            var sort = spec.Sort ?? ds.DefaultSort;
            string order = "(SELECT NULL)";
            if (sort != null)
            {
                var f = ds.Field(sort.By);
                // "sort by pending / collected" on a list means the column behind that measure
                if (f == null)
                {
                    var column = ds.Metric(sort.By) is { } m ? Regex.Match(m.Sql, @"SUM\((?:CASE WHEN )?(\w+)").Groups[1].Value : "";
                    f = column.Length > 0 ? ds.Field(column) : null;
                    f ??= ds.DefaultSort == null ? null : ds.Field(ds.DefaultSort.By);
                }
                if (f != null && user.CanSee(f) && !(ds.Key == "rankings" && f.Key == "subject"))
                {
                    var dir = sort.Desc ? "DESC" : "ASC";
                    order = f.Key == "class" ? GroupOrder("class", sort.Desc) : $"[{f.Key}] {dir}";
                    if (ds.Field("student") != null && f.Key != "student") order += ", [student]";
                }
            }
            rows.Append($"WITH base AS ({source}) SELECT TOP ({limit}) {string.Join(", ", select)} FROM base{whereSql} ORDER BY {order}");
            var totals = string.Join(", ", metrics.Select(m => $"{m.Sql} AS [{m.Key}]"));
            summary.Append($"WITH base AS ({source}) SELECT COUNT(*) AS [__rows], {totals} FROM base{whereSql}");
        }

        return new CompiledQuery
        {
            Dataset = ds,
            Rows = new SqlText(rows.ToString(), parameters),
            Summary = new SqlText(summary.ToString(), parameters),
            Columns = columns,
            HiddenColumns = hidden,
            Metrics = metrics,
            Groups = groups,
            Limit = limit,
        };
    }

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    static string GroupOrder(string key, bool desc)
    {
        var dir = desc ? " DESC" : " ASC";
        // "5th" < "10th": order classes by their leading number
        return key == "class"
            ? $"ISNULL(TRY_CAST(LEFT([class], PATINDEX('%[^0-9]%', [class] + 'x') - 1) AS INT), 999){dir}, [class]{dir}"
            : $"[{key}]{dir}";
    }

    static string Comparison(string op) => op switch
    {
        "eq" => "=", "neq" => "<>", "gt" => ">", "gte" => ">=", "lt" => "<", "lte" => "<=",
        _ => throw new QueryRejectedException($"Condition '{op}' samajh nahi aayi."),
    };

    static string Condition(Field field, Filter f, AddParameter add)
    {
        var col = $"[{field.Key}]";
        var op = (f.Op ?? "eq").ToLowerInvariant();
        if (op == "empty") return field.Type == FieldType.Text ? $"{col} IS NULL OR {col} IN ('', 'Not set')" : $"{col} IS NULL";
        if (op == "notempty") return field.Type == FieldType.Text ? $"{col} IS NOT NULL AND {col} NOT IN ('', 'Not set')" : $"{col} IS NOT NULL";
        if (f.Values.Count == 0) throw new QueryRejectedException($"'{field.Label}' ke liye value nahi mili.");
        if (f.Values.Count > MaxFilterValues) throw new QueryRejectedException("Bahut zyada values.");

        object Value(string raw)
        {
            raw = (raw ?? "").Trim();
            switch (field.Type)
            {
                case FieldType.Number:
                case FieldType.Money:
                case FieldType.Percent:
                    if (decimal.TryParse(raw.Replace(",", "").Replace("₹", "").Replace("%", ""), System.Globalization.NumberStyles.Number, Fmt.Inv, out var n)) return n;
                    throw new QueryRejectedException($"'{field.Label}' ke liye number chahiye, '{raw}' mila.");
                case FieldType.Date:
                    if (DateTime.TryParseExact(raw, "yyyy-MM-dd", Fmt.Inv, System.Globalization.DateTimeStyles.None, out var d)) return d;
                    throw new QueryRejectedException($"'{field.Label}' ke liye date (yyyy-mm-dd) chahiye, '{raw}' mili.");
                default:
                    return raw.Length > 200 ? raw[..200] : raw;
            }
        }

        switch (op)
        {
            case "eq": return $"{col} = {add(Value(f.Values[0]))}";
            case "neq": return $"{col} <> {add(Value(f.Values[0]))} OR {col} IS NULL";
            case "in": return $"{col} IN ({string.Join(", ", f.Values.Select(v => add(Value(v))))})";
            case "notin": return $"{col} NOT IN ({string.Join(", ", f.Values.Select(v => add(Value(v))))}) OR {col} IS NULL";
            case "contains":
                if (field.Type != FieldType.Text) throw new QueryRejectedException($"'{field.Label}' par text search nahi ho sakta.");
                return string.Join(" OR ", f.Values.Select(v =>
                    $"{col} LIKE {add("%" + v.Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%")}"));
            case "gt": case "gte": case "lt": case "lte":
                return $"{col} {Comparison(op)} {add(Value(f.Values[0]))}";
            case "between":
                if (f.Values.Count < 2) throw new QueryRejectedException("'between' ke liye do values chahiye.");
                return $"{col} >= {add(Value(f.Values[0]))} AND {col} <= {add(Value(f.Values[1]))}";
            default:
                throw new QueryRejectedException($"Condition '{op}' samajh nahi aayi.");
        }
    }
}
