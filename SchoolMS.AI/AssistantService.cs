using Microsoft.Data.SqlClient;
using SchoolMS.AI.Answers;
using SchoolMS.AI.Llm;
using SchoolMS.AI.Query;
using SchoolMS.AI.Semantic;
using SchoolMS.AI.Understanding;

namespace SchoolMS.AI;

public sealed record QueryResult(CompiledQuery Query, List<Dictionary<string, object?>> Rows, Dictionary<string, object?> Summary);

public sealed record DatasetHealth(string Dataset, bool Ok, int Rows, string? Error);

/// <summary>
/// The assistant: understand the question (built-in engine, optionally helped by a language model), run read-only
/// queries, write the answer. Stateless - one instance serves every user.
/// </summary>
public sealed class AssistantService
{
    readonly AssistantOptions _options;
    readonly ReadOnlyRunner _runner;
    readonly LookupDirectory _lookups;
    readonly ILlmClient? _llm;
    readonly Action<string, Exception> _log;
    readonly Func<DateTime> _today;

    public AssistantService(AssistantOptions options, string connectionString, ILlmClient? llm = null,
        Action<string, Exception>? log = null, Func<DateTime>? today = null)
    {
        _options = options;
        _runner = new ReadOnlyRunner(connectionString, options.QueryTimeoutSeconds);
        _lookups = new LookupDirectory(_runner);
        _llm = llm;
        _log = log ?? ((_, _) => { });
        _today = today ?? (() => DateTime.Today);
    }

    public string EngineName => _llm == null ? "built-in" : "built-in + " + _llm.Name;

    public async Task<AssistantReply> AskAsync(string question, QuerySpec? previous, UserScope user, CancellationToken ct = default)
    {
        question = (question ?? "").Trim();
        var today = _today();
        Lookups lookups;
        try { lookups = await _lookups.GetAsync(ct); }
        catch (SqlException ex)
        {
            _log("Database not reachable", ex);
            return new AssistantReply { Text = "Database se connection nahi ho pa raha. Connection string aur SQL Server check karein." };
        }

        // a context the user may no longer see must not leak into a follow-up
        if (previous != null && (SchoolCatalog.Find(previous.Dataset) is not { } old || !user.CanSee(old))) previous = null;

        var plan = new RuleBasedPlanner(lookups, today).Create(question, previous);
        var engine = "built-in";
        var notes = new List<string>();
        if (_llm != null && (!plan.Confident || string.Equals(_options.LlmMode, "Primary", StringComparison.OrdinalIgnoreCase)) && plan.Reply == null)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(_options.LlmTimeoutSeconds));
                var fromModel = await new LlmPlanner(_llm).CreateAsync(question, previous, lookups, user, today, timeout.Token);
                // the model may add understanding, but it may not drop a student / teacher the built-in engine recognised
                if (fromModel != null && fromModel.Queries.Count > 0 && !LosesPerson(plan, fromModel)) { plan = fromModel; engine = "ai-model"; }
                else if (fromModel?.Reply != null && !plan.Understood) { plan = fromModel; engine = "ai-model"; }
                else if (fromModel == null) notes.Add("AI model ka jawab jaanch me pass nahi hua, isliye built-in engine ka jawab hai.");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _log("AI model call failed", ex);
                notes.Add("AI model se jawab nahi mila (band hai ya slow hai), isliye built-in engine ka jawab hai.");
            }
        }

        var reply = new AssistantReply { Engine = engine };
        reply.Warnings.AddRange(plan.Warnings);
        reply.Warnings.AddRange(notes);
        if (plan.Unknown.Count > 0 && plan.Queries.Count > 0)
            reply.Warnings.Add($"Ye shabd samajh nahi aaye aur result par lagu NAHI hue: {string.Join(", ", plan.Unknown.Take(8))}");

        if (plan.Reply != null)
        {
            reply.Text = plan.Reply;
            reply.Suggestions = Starters(user);
            reply.Context = previous;
            return reply;
        }
        if (plan.Queries.Count == 0)
        {
            reply.Text = "Maaf kijiye, ye sawaal samajh nahi aaya" +
                         (plan.Unknown.Count > 0 ? $" (**{string.Join(", ", plan.Unknown.Take(6))}**)" : "") +
                         ". Report ka naam saaf likhein — jaise *fees pending, collection, attendance, marks, students, kharcha, salary, lecture*.";
            reply.Suggestions = Starters(user);
            reply.Context = previous;
            return reply;
        }

        var several = plan.Queries.Count > 1;
        foreach (var planned in plan.Queries)
        {
            var ds = SchoolCatalog.Find(planned.Spec.Dataset)!;
            if (!user.CanSee(ds))
            {
                if (!several) reply.Text = $"🔒 Aapke login ko **{ds.Title}** dekhne ka right nahi hai. Admin se permission lein.";
                continue;
            }
            try
            {
                var result = await RunAsync(planned.Spec, user, _options.ChatRowLimit, ct);
                var block = AnswerComposer.Compose(planned.Title, planned.Spec, result.Query, result.Rows, result.Summary, today);
                if (block.Table == null) await ExplainEmptyAsync(block, planned.Spec, user, ct);
                reply.Blocks.Add(block);
            }
            catch (QueryRejectedException ex)
            {
                reply.Warnings.Add($"{planned.Title}: {ex.Message}");
            }
            catch (SqlException ex)
            {
                _log($"Query failed for {ds.Key}", ex);
                reply.Warnings.Add(ex.Number is 208 or 207
                    ? $"{planned.Title}: ye module is database me abhi nahi hai (table / column missing)."
                    : $"{planned.Title}: database se data nahi aa saka. Thodi der baad dobara try karein.");
            }
        }

        if (reply.Blocks.Count == 0)
        {
            if (reply.Text.Length == 0) reply.Text = reply.Warnings.Count > 0 ? "Ye report nahi ban payi." : "🔒 Aapke login ko ye data dekhne ka right nahi hai.";
            reply.Suggestions = Starters(user);
            reply.Context = previous;
            return reply;
        }
        reply.Text = several ? "Ye rahi poori report:" : "";
        reply.Context = several ? null : reply.Blocks[0].Spec;
        reply.Suggestions = several ? Starters(user) : FollowUps(reply.Blocks[0].Spec);
        return reply;
    }

    static bool LosesPerson(Plan rules, Plan model)
    {
        bool Person(Plan p) => p.Queries.Any(q => q.Spec.Filters.Any(f => f.Field is "student_id" or "faculty_id" or "student" or "faculty" or "teacher"));
        return Person(rules) && !Person(model);
    }

    /// <summary>"Nothing found for today" is more useful with the date of the latest entry that does exist.</summary>
    async Task ExplainEmptyAsync(ReportBlock block, QuerySpec spec, UserScope user, CancellationToken ct)
    {
        var ds = SchoolCatalog.Find(spec.Dataset)!;
        if (ds.DateField == null || (spec.DateRange == null && spec.Compare.Count == 0)) return;
        var probe = spec.Clone();
        probe.DateRange = null; probe.Compare.Clear(); probe.GroupBy.Clear(); probe.Having.Clear();
        probe.Sort = new SortSpec(ds.DateField, true); probe.Limit = 1;
        var latest = await RunAsync(probe, user, 1, ct);
        var value = latest.Rows.FirstOrDefault()?.GetValueOrDefault(ds.DateField);
        block.Summary += value is DateTime d
            ? $"\nIn filters ke saath sabse aakhri entry **{d.ToString("dd MMM yyyy", Fmt.Inv)}** ki hai."
            : "\nIn filters ke saath kisi bhi date ka data nahi hai.";
    }

    public async Task<QueryResult> RunAsync(QuerySpec spec, UserScope user, int rowLimit, CancellationToken ct = default)
    {
        var query = SqlCompiler.Compile(spec, user, rowLimit);
        var results = await _runner.RunAsync(ct, query.Rows, query.Summary);
        ReadOnlyRunner.FormatStudentNames(results[0]);
        return new QueryResult(query, results[0], results[1].FirstOrDefault() ?? new());
    }

    /// <summary>Runs every report once, to show which ones work on the configured database.</summary>
    public async Task<List<DatasetHealth>> CheckAsync(CancellationToken ct = default)
    {
        var list = new List<DatasetHealth>();
        foreach (var ds in SchoolCatalog.All)
        {
            try
            {
                var r = await RunAsync(new QuerySpec { Dataset = ds.Key }, UserScope.Admin, 1, ct);
                list.Add(new DatasetHealth(ds.Key, true, Convert.ToInt32(r.Summary.GetValueOrDefault("__rows") ?? 0), null));
            }
            catch (Exception ex) when (ex is SqlException or QueryRejectedException)
            {
                list.Add(new DatasetHealth(ds.Key, false, 0, ex.Message));
            }
        }
        return list;
    }

    public static List<string> Starters(UserScope user)
    {
        var all = new (string Dataset, string Text)[]
        {
            ("students", "Aaj ki poori report"),
            ("collections", "Is mahine ki fee collection chart me"),
            ("fee_dues", "Class wise pending fees"),
            ("fee_dues", "Sabse jyada pending wale 10 students"),
            ("attendance", "Aaj kaun kaun absent hai"),
            ("attendance", "75% se kam attendance wale"),
            ("rankings", "Top 5 students"),
            ("income_expense", "Pichle 3 mahine ka income vs expense"),
            ("students", "Class wise students pie chart"),
            ("lectures", "Is hafte ke lectures"),
        };
        return all.Where(s => user.CanSee(SchoolCatalog.Find(s.Dataset)!)).Select(s => s.Text).Distinct().Take(6).ToList();
    }

    static List<string> FollowUps(QuerySpec spec)
    {
        var ds = SchoolCatalog.Find(spec.Dataset)!;
        var list = new List<string>();
        if (!spec.GroupBy.Contains("class") && ds.Field("class") is { Groupable: true }) list.Add("Isko class wise dikhao");
        if (spec.GroupBy.Count == 0 && ds.Key is "expenses") list.Add("Category wise chart me");
        if (spec.GroupBy.Count == 0 && ds.Key is "collections") list.Add("Isko payment mode wise dikhao");
        if (spec.GroupBy.Count > 0 && spec.Chart != "pie" && spec.Compare.Count == 0) list.Add("Isko pie chart me");
        if (ds.DateField != null && spec.Compare.Count == 0 && ds.Key is "collections" or "expenses" or "income_expense" or "attendance")
        {
            if (!spec.GroupBy.Contains("month")) list.Add("Isko month wise dikhao");
            if (spec.DateRange?.Label != "Pichle mahine") list.Add("Aur pichle mahine ka?");
        }
        if (!spec.GroupBy.Contains("batch") && ds.Field("batch") is { Groupable: true } && list.Count < 4) list.Add("Isko batch wise dikhao");
        return list.Take(4).ToList();
    }
}
