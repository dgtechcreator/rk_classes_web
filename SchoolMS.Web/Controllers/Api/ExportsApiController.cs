using Microsoft.AspNetCore.Mvc;
using SchoolMS.Domain;
using SchoolMS.Services;
using SchoolMS.Web.Auth;
using SchoolMS.Web.Utils;

namespace SchoolMS.Web.Controllers.Api;

/// <summary>Excel downloads of the finance screens for the app. Opened with ?token= (a link outside the app, like the PDFs).
/// Each needs the same right as the screen it is downloaded from.</summary>
[ApiController]
[Route("api/exports")]
public class ExportsApiController(FeesService fees, FeeStructureService structures, ExpensesService expenses, LookupService lookup, MarksService marks) : ControllerBase
{
    IActionResult Excel(FinanceExports.ExcelFile f) => File(f.Bytes, XlsxWriter.ContentType, f.Name);

    /// <summary>Fees Payment: all students with their fee position + every receipt.</summary>
    [HttpGet("all-fees")]
    [ApiRequirePermission("fee_collection")]
    public IActionResult AllFees() => Excel(FinanceExports.AllFees(fees));

    [HttpGet("class-report")]
    [ApiRequirePermission("marks_report")]
    public IActionResult ClassReport(int classId, int sectionId, int? yearId = null, string? batchName = null)
        => Excel(FinanceExports.ClassTestMarks(marks, yearId ?? lookup.GetCurrentYearId() ?? 0, classId, sectionId, batchName));

    [HttpGet("finance")]
    [ApiRequirePermission("finance_view")]
    public IActionResult Finance() => Excel(FinanceExports.Breakdown(fees, lookup));

    [HttpGet("finance-students")]
    [ApiRequirePermission("finance_view")]
    public IActionResult FinanceStudents(string? className = null, string? batchName = null, string? sectionName = null, bool anyBatch = false,
        bool noMedium = false, string? status = null, string? q = null)
        => Excel(FinanceExports.Students(fees, className, batchName, sectionName, anyBatch, noMedium, status, q));

    // Same audience as the "Fees This Month" screen: admin only.
    [HttpGet("month-fees")]
    [ApiRequireAdmin]
    public IActionResult MonthFees(int year, int month, string? mode = null, string? className = null, string? q = null)
    {
        if (year < 2000 || year > 2100 || month < 1 || month > 12) return BadRequest(new { error = "Invalid month." });
        return Excel(FinanceExports.MonthFees(fees, year, month, mode, className, q));
    }

    [HttpGet("payments")]
    [ApiRequirePermission("fee_collection")]
    public IActionResult Payments(string? search = null, string? month = null, int? feeType = null)
        => Excel(FinanceExports.Payments(fees, search, month, feeType));

    [HttpGet("fees-due")]
    [ApiRequirePermission("fees_due")]
    public IActionResult FeesDue(int? yearId = null, int? classId = null, int? sectionId = null, int? feeTypeId = null, string? status = null)
        => Excel(FinanceExports.FeesDue(structures, yearId ?? lookup.GetCurrentYearId(), classId, sectionId, feeTypeId, status));

    [HttpGet("expenses")]
    [ApiRequirePermission("expenses_view")]
    public IActionResult Expenses(string? search = null, int? category = null, string? ym = null, DateTime? from = null, DateTime? to = null, bool all = false)
    {
        var (f, t, _) = ExpenseRange.Resolve(ym, from, to, all);
        return Excel(FinanceExports.Expenses(expenses, search, category, f, t));
    }
}
