using SchoolMS.AI.Query;

namespace SchoolMS.AI.Answers;

/// <summary>What the chat window receives. Cells are already formatted; the window only displays them.</summary>
public sealed class AssistantReply
{
    public string Text { get; set; } = "";
    public List<ReportBlock> Blocks { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<string> Suggestions { get; set; } = new();
    /// <summary>Sent back with the next question so that "isko month wise dikhao" works.</summary>
    public QuerySpec? Context { get; set; }
    /// <summary>"built-in" or "ai-model": who understood the question.</summary>
    public string Engine { get; set; } = "built-in";
}

public sealed class ReportBlock
{
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    /// <summary>How the question was understood: period, filters, grouping.</summary>
    public List<string> Chips { get; set; } = new();
    public List<Kpi> Kpis { get; set; } = new();
    public TableData? Table { get; set; }
    public ChartData? Chart { get; set; }
    public string? Rule { get; set; }
    public QuerySpec Spec { get; set; } = new();
}

public sealed record Kpi(string Label, string Value);

public sealed record ColumnData(string Label, string Type);

public sealed class TableData
{
    public List<ColumnData> Columns { get; set; } = new();
    public List<List<string>> Rows { get; set; } = new();
    public int TotalRows { get; set; }
}

public sealed class ChartData
{
    public string Type { get; set; } = "bar";
    public List<string> Labels { get; set; } = new();
    public List<ChartSeries> Series { get; set; } = new();
    /// <summary>"money", "number" or "percent".</summary>
    public string ValueType { get; set; } = "number";
    public bool Stacked { get; set; }
    public string? Note { get; set; }
}

public sealed record ChartSeries(string Name, List<decimal?> Values);
