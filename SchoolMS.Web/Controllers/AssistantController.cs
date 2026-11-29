using Microsoft.AspNetCore.Mvc;
using SchoolMS.AI;
using SchoolMS.AI.Answers;
using SchoolMS.AI.Query;
using SchoolMS.Web.Filters;
using SchoolMS.Web.Utils;

namespace SchoolMS.Web.Controllers;

/// <summary>
/// The floating AI chat box. Staff only; every report is checked against the user's module rights (Class
/// Representatives are blocked by ClassRepGuardFilter). It only reads data.
/// </summary>
[RequireLogin]
public class AssistantController(AssistantService assistant, AssistantOptions options, ILogger<AssistantController> log) : Controller
{
    public class AskRequest
    {
        public string? Question { get; set; }
        public QuerySpec? Context { get; set; }
    }

    UserScope Scope()
    {
        var session = HttpContext.Session;
        return new UserScope { IsAdmin = session.GetInt32("RoleId") == 1, Has = session.HasPerm };
    }

    [HttpGet]
    public IActionResult Info() => options.Enabled
        ? Json(new { engine = assistant.EngineName, suggestions = AssistantService.Starters(Scope()), help = SchoolMS.AI.Understanding.RuleBasedPlanner.HelpText })
        : NotFound();

    [HttpPost]
    public async Task<IActionResult> Ask([FromBody] AskRequest? request, CancellationToken ct)
    {
        if (!options.Enabled) return NotFound();
        var question = request?.Question?.Trim() ?? "";
        if (question.Length == 0 || question.Length > 600)
            return BadRequest(new { error = "Sawaal likhein (zyada se zyada 600 akshar)." });
        try
        {
            log.LogInformation("Assistant question by user {UserId}: {Question}", HttpContext.Session.GetUserId(), question);
            return Json(await assistant.AskAsync(question, request!.Context, Scope(), ct));
        }
        catch (OperationCanceledException) { return new EmptyResult(); }
        catch (Exception ex)
        {
            log.LogError(ex, "Assistant failed");
            return StatusCode(500, new { error = "Kuch gadbad ho gayi. Sawaal dobara bhejein." });
        }
    }

    /// <summary>The report on screen as an Excel file, with all its rows.</summary>
    [HttpPost]
    public async Task<IActionResult> Export([FromBody] QuerySpec? spec, CancellationToken ct)
    {
        if (!options.Enabled) return NotFound();
        if (spec == null) return BadRequest(new { error = "Report nahi mili." });
        try
        {
            var result = await assistant.RunAsync(spec, Scope(), options.ExportRowLimit, ct);
            var columns = result.Query.Columns.Where(c => !result.Query.HiddenColumns.Contains(c.Key)).ToList();
            var title = result.Query.Dataset.Title;
            var chips = AnswerComposer.Compose(title, spec, result.Query, result.Rows, result.Summary, DateTime.Today).Chips;

            var data = new XlsxSheet(title, columns.Select(c => c.Label).ToArray());
            foreach (var row in result.Rows)
                data.Add(columns.Select(c => Cell(c, row.GetValueOrDefault(c.Key), spec)).ToArray());

            var about = new XlsxSheet("Report info", "Item", "Value");
            about.Add("Report", title);
            foreach (var chip in chips) about.Add("Filter", chip);
            foreach (var m in result.Query.Metrics)
                if (result.Summary.GetValueOrDefault(m.Key) is { } v) about.Add(m.Label + " (poore data ka)", v);
            about.Add("Rows", result.Rows.Count);
            about.Add("Total matching", result.Summary.GetValueOrDefault("__rows"));
            if (result.Query.Dataset.Rule != null) about.Add("Rule", result.Query.Dataset.Rule);
            about.Add("Bana", DateTime.Now.ToString("dd-MM-yyyy hh:mm tt"));

            var name = $"{string.Concat(title.Where(char.IsLetterOrDigit))}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx";
            return File(XlsxWriter.Write(data, about), XlsxWriter.ContentType, name);
        }
        catch (QueryRejectedException ex) { return BadRequest(new { error = ex.Message }); }
        catch (Microsoft.Data.SqlClient.SqlException ex)
        {
            log.LogError(ex, "Assistant export failed");
            return StatusCode(500, new { error = "Excel ke liye data nahi aa saka." });
        }
    }

    static object? Cell(ResultColumn column, object? value, QuerySpec spec) => value switch
    {
        null => null,
        int n when column.Key == "period" && n >= 0 && n < spec.Compare.Count => spec.Compare[n].Text,
        DateTime d when column.Key == "month" => d.ToString("MMM yyyy"),
        DateTime or int or long or decimal or double => value,
        byte or short => Convert.ToInt32(value),
        TimeSpan t => DateTime.Today.Add(t).ToString("h:mm tt"),
        _ => value.ToString(),
    };

    /// <summary>Admin: which reports work on the configured database.</summary>
    [HttpGet]
    public async Task<IActionResult> Health(CancellationToken ct)
        => HttpContext.Session.GetInt32("RoleId") == 1 ? Json(await assistant.CheckAsync(ct)) : Forbid();
}
