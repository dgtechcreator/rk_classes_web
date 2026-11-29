using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SchoolMS.AI.Query;
using SchoolMS.AI.Semantic;
using SchoolMS.AI.Understanding;

namespace SchoolMS.AI.Llm;

/// <summary>
/// Asks a language model to turn a free-form question into a <see cref="QuerySpec"/>. The model only ever sees the
/// question and the names of reports / columns / classes - never rows from the database, never student or teacher
/// lists - and it cannot write SQL: its reply is validated against the catalog like any other request.
/// </summary>
public sealed class LlmPlanner(ILlmClient client)
{
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString };

    public async Task<Plan?> CreateAsync(string question, QuerySpec? previous, Lookups lookups, UserScope user, DateTime today, CancellationToken ct)
    {
        var prompt = SystemPrompt(lookups, user, today);
        var message = previous == null ? question
            : $"Previous request (use it only if the question is a follow-up): {JsonSerializer.Serialize(previous)}\nQuestion: {question}";
        var reply = await client.CompleteJsonAsync(prompt, message, ct);
        return Read(reply, lookups, user);
    }

    /// <summary>Parses and validates the model's reply; null when it cannot be trusted.</summary>
    public static Plan? Read(string reply, Lookups lookups, UserScope user)
    {
        try
        {
            var start = reply.IndexOf('{');
            var end = reply.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            if (JsonNode.Parse(reply[start..(end + 1)]) is not JsonObject node) return null;
            if (node["cannot"] is JsonValue cannot) return new Plan { Reply = cannot.ToString() };
            if (node["query"] is JsonObject inner) node = (JsonObject)inner.DeepClone();
            Tidy(node);
            var spec = node.Deserialize<QuerySpec>(Json);
            if (spec == null) return null;
            var ds = SchoolCatalog.Find(spec.Dataset);
            if (ds == null) return null;
            spec.Dataset = ds.Key;
            spec.RemovedDefaults.Clear();
            foreach (var f in spec.Filters) { f.Label = null; Canonical(f, lookups); }
            if (spec.DateRange != null) spec.DateRange = spec.DateRange.From.Year < 1990 ? null : new DateRange(spec.DateRange.From, spec.DateRange.To);
            if (spec.Limit <= 0) spec.Limit = null;
            if (spec.Chart is not ("bar" or "line" or "pie" or "none")) spec.Chart = null;
            SqlCompiler.Compile(spec, user, 10);   // throws when the model invented a name
            var plan = new Plan();
            plan.Queries.Add(new PlannedQuery(ds.Title, spec));
            return plan;
        }
        catch (Exception ex) when (ex is JsonException or QueryRejectedException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Small models send nulls, bare strings and numbers where lists of strings are expected.</summary>
    static void Tidy(JsonObject node)
    {
        foreach (var key in node.Where(p => p.Value == null || p.Value is JsonValue v && v.ToString() is "" or "null").Select(p => p.Key).ToList()) node.Remove(key);
        foreach (var name in new[] { "metrics", "groupBy" })
            if (node[name] is JsonValue single) node[name] = new JsonArray(single.ToString());
        if (node["dateRange"] is JsonObject range && (range["from"] == null || range["to"] == null)) node.Remove("dateRange");
        if (node["sort"] is JsonObject sort && sort["by"] == null) node.Remove("sort");
        if (node["filters"] is not JsonArray filters) return;
        foreach (var f in filters.OfType<JsonObject>())
        {
            var raw = f["values"] ?? f["value"];
            var values = raw switch
            {
                JsonArray a => a.Where(x => x != null).Select(x => x!.ToString()).ToList(),
                null => new List<string>(),
                _ => new List<string> { raw.ToString() },
            };
            f.Remove("value");
            f["values"] = new JsonArray(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
        }
    }

    static void Canonical(Filter f, Lookups l)
    {
        var known = f.Field switch
        {
            "class" => l.Classes, "medium" => l.Mediums, "batch" => l.Batches, "subject" => l.Subjects, "exam" => l.Exams,
            "payment_mode" => l.PaymentModes, "fee_type" => l.FeeTypes, "category" => l.ExpenseCategories, "academic_year" => l.Years,
            _ => null,
        };
        if (known == null || f.Op == "contains") return;
        for (int i = 0; i < f.Values.Count; i++)
        {
            var v = f.Values[i].Trim();
            var match = known.FirstOrDefault(k => k.Equals(v, StringComparison.OrdinalIgnoreCase));
            if (match == null && f.Field == "class")
            {
                var digits = new string(v.Where(char.IsDigit).ToArray());
                match = digits.Length > 0 ? known.FirstOrDefault(k => new string(k.Where(char.IsDigit).ToArray()) == digits) : null;
            }
            // a value that does not exist must not quietly become "no records"
            f.Values[i] = match ?? throw new QueryRejectedException($"'{v}' database me nahi hai.");
        }
    }

    static string SystemPrompt(Lookups l, UserScope user, DateTime today)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You convert a question about a coaching institute's database into ONE JSON report request. The question may be in Hinglish, Hindi or English.");
        sb.AppendLine($"Today is {today:yyyy-MM-dd} ({today.DayOfWeek}). Weeks start on Monday.");
        sb.AppendLine("Reply with JSON only, shape:");
        sb.AppendLine("""{"dataset":"key","metrics":["m"],"groupBy":["field or day/week/month/year"],"filters":[{"field":"f","op":"eq","values":["v"]}],"having":[{"metric":"m","op":"lt","value":75}],"dateRange":{"from":"yyyy-MM-dd","to":"yyyy-MM-dd"},"sort":{"by":"field or metric","desc":true},"limit":10,"chart":"bar|line|pie|null"}""");
        sb.AppendLine("Rules: use only the keys listed below. Leave out anything the question does not ask for. Empty groupBy means a list of rows with totals.");
        sb.AppendLine("Filter ops: eq neq in notin contains gt gte lt lte between empty notempty. For a person's name use field \"student\" or \"faculty\" with op contains.");
        sb.AppendLine("'having' filters on a metric after grouping. If the question cannot be answered from these reports, reply {\"cannot\":\"short reason in Hinglish\"}. Never invent a filter.");
        sb.AppendLine();
        sb.AppendLine("REPORTS:");
        foreach (var d in SchoolCatalog.All.Where(user.CanSee))
        {
            sb.AppendLine($"- {d.Key}: {d.Description}{(d.DateField == null && !d.DateHandledBySource ? " (no date filter)" : "")}");
            sb.AppendLine("  fields: " + string.Join(", ", d.Fields.Where(f => !f.Hidden && user.CanSee(f)).Select(f => f.Key + (f.Groupable ? "*" : ""))));
            sb.AppendLine("  metrics: " + string.Join(", ", d.Metrics.Select(m => m.Key)));
        }
        sb.AppendLine("(* = can be used in groupBy)");
        sb.AppendLine();
        sb.AppendLine("VALUES IN THE DATABASE:");
        void Values(string name, List<string> v) { if (v.Count > 0) sb.AppendLine($"{name}: {string.Join(" | ", v.Take(60))}"); }
        Values("class", l.Classes); Values("medium", l.Mediums); Values("batch", l.Batches); Values("subject", l.Subjects); Values("exam", l.Exams);
        Values("payment_mode", l.PaymentModes); Values("fee_type", l.FeeTypes); Values("category", l.ExpenseCategories); Values("academic_year", l.Years);
        sb.AppendLine("fee_status: Paid | Partial | Unpaid | Fee not set. attendance status: Present | Absent | Late.");
        return sb.ToString();
    }
}
