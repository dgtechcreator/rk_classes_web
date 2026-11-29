using System.Text.Json.Serialization;

namespace SchoolMS.AI.Query;

/// <summary>
/// A report request in a form that is safe to execute: it names a dataset, fields and measures from the catalog and
/// carries plain values. It can never contain SQL - <see cref="SqlCompiler"/> refuses any name it does not know.
/// The chat window sends it back for follow-up questions and Excel export; it is validated again every time.
/// </summary>
public sealed class QuerySpec
{
    public string Dataset { get; set; } = "";
    public List<string> Metrics { get; set; } = new();
    public List<string> GroupBy { get; set; } = new();
    public List<Filter> Filters { get; set; } = new();
    public List<Having> Having { get; set; } = new();
    public DateRange? DateRange { get; set; }
    /// <summary>Two or more periods to put side by side ("this month vs last month").</summary>
    public List<DateRange> Compare { get; set; } = new();
    public SortSpec? Sort { get; set; }
    public int? Limit { get; set; }
    /// <summary>"bar", "line", "pie", "none" or null (automatic).</summary>
    public string? Chart { get; set; }
    /// <summary>Default filters of the dataset the user explicitly switched off ("all students", "inactive too").</summary>
    public List<string> RemovedDefaults { get; set; } = new();

    public QuerySpec Clone() => new()
    {
        Dataset = Dataset,
        Metrics = new(Metrics),
        GroupBy = new(GroupBy),
        Filters = Filters.Select(f => new Filter(f.Field, f.Op, f.Values.ToArray()) { Label = f.Label }).ToList(),
        Having = Having.Select(h => new Having(h.Metric, h.Op, h.Value)).ToList(),
        DateRange = DateRange,
        Compare = new(Compare),
        Sort = Sort == null ? null : new SortSpec(Sort.By, Sort.Desc),
        Limit = Limit,
        Chart = Chart,
        RemovedDefaults = new(RemovedDefaults),
    };
}

/// <summary>Operators: eq, neq, in, notin, contains, gt, gte, lt, lte, between, empty, notempty.</summary>
public sealed class Filter
{
    public string Field { get; set; } = "";
    public string Op { get; set; } = "eq";
    public List<string> Values { get; set; } = new();
    /// <summary>Optional text shown to the user instead of the raw values (student names instead of ids).</summary>
    public string? Label { get; set; }

    public Filter() { }
    public Filter(string field, string op, params string[] values) { Field = field; Op = op; Values = values.ToList(); }
}

/// <summary>A condition on a calculated measure of a grouped report ("attendance below 75%").</summary>
public sealed class Having
{
    public string Metric { get; set; } = "";
    public string Op { get; set; } = "gt";
    public decimal Value { get; set; }
    public Having() { }
    public Having(string metric, string op, decimal value) { Metric = metric; Op = op; Value = value; }
}

public sealed class DateRange
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public string? Label { get; set; }
    public DateRange() { }
    public DateRange(DateTime from, DateTime to, string? label = null)
    {
        From = from.Date <= to.Date ? from.Date : to.Date;
        To = from.Date <= to.Date ? to.Date : from.Date;
        Label = label;
    }
    [JsonIgnore]
    public string Text => From == To ? From.ToString("dd MMM yyyy", Fmt.Inv) : $"{From.ToString("dd MMM yyyy", Fmt.Inv)} – {To.ToString("dd MMM yyyy", Fmt.Inv)}";
}

public sealed class SortSpec
{
    public string By { get; set; } = "";
    public bool Desc { get; set; }
    public SortSpec() { }
    public SortSpec(string by, bool desc) { By = by; Desc = desc; }
}
