using SchoolMS.AI.Query;

namespace SchoolMS.AI.Semantic;

public enum FieldType { Text, Number, Money, Date, Percent }

/// <summary>One column of a dataset. <see cref="Key"/> is also the column alias produced by the dataset's SQL.</summary>
public sealed record Field(string Key, string Label, FieldType Type = FieldType.Text)
{
    public bool Groupable { get; init; }
    /// <summary>Hidden fields can be filtered on but are never offered as a column.</summary>
    public bool Hidden { get; init; }
    /// <summary>Columns that travel with this one when grouping (so two students with the same name stay two rows).</summary>
    public string[] Companions { get; init; } = Array.Empty<string>();
    /// <summary>Only these rights may see the column (empty = anyone who may see the dataset).</summary>
    public string[] Rights { get; init; } = Array.Empty<string>();
}

/// <summary>A calculated number: an aggregate expression over the dataset's columns (constant text, never user input).</summary>
public sealed record Metric(string Key, string Label, string Sql, FieldType Type = FieldType.Number)
{
    /// <summary>True when the values of separate groups may be added up (sums and counts, not averages or %).</summary>
    public bool Additive { get; init; } = true;
}

/// <summary>A condition applied unless the question overrides it ("only active students").</summary>
public sealed record DefaultFilter(string Key, string Field, string Op, string Value, string Label)
{
    /// <summary>A filter on any of these fields replaces the default.</summary>
    public string[] OverriddenBy { get; init; } = Array.Empty<string>();
}

/// <summary>Builds the parameter name for a value used inside a dataset's own SQL.</summary>
public delegate string AddParameter(object value);

public sealed class Dataset
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    /// <summary>Told to the optional AI model so it can pick the right dataset.</summary>
    public required string Description { get; init; }
    /// <summary>A SELECT whose column aliases are the field keys. Receives the request for datasets that must push a
    /// condition inside (class totals of a ranking, payments inside a period).</summary>
    public required Func<QuerySpec, AddParameter, string> Source { get; init; }
    public required List<Field> Fields { get; init; }
    public required List<Metric> Metrics { get; init; }
    public required string[] DefaultMetrics { get; init; }
    public required string[] DetailColumns { get; init; }
    /// <summary>Field the question's date range applies to; null = the data is a current position without a date.</summary>
    public string? DateField { get; init; }
    public SortSpec? DefaultSort { get; init; }
    public List<DefaultFilter> Defaults { get; init; } = new();
    /// <summary>Module rights, any one of which allows the dataset. Empty = administrator only.</summary>
    public string[] Rights { get; init; } = Array.Empty<string>();
    /// <summary>How the figures are calculated; shown under the answer so it can be checked.</summary>
    public string? Rule { get; init; }
    /// <summary>The source uses the date range itself (so it is not applied as an outer filter).</summary>
    public bool DateHandledBySource { get; init; }

    public Field? Field(string key) => Fields.FirstOrDefault(f => f.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
    public Metric? Metric(string key) => Metrics.FirstOrDefault(m => m.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
}
