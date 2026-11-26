using Microsoft.AspNetCore.Mvc;
using SchoolMS.Services;
using SchoolMS.Web.Filters;

namespace SchoolMS.Web.Controllers;

[RequireLogin]
public class DashboardController(LookupService lookup, AttendanceService attSvc, FeesService feesSvc, SchoolMS.Repository.ActivityRepo activityRepo, BirthdayService birthdays) : Controller
{
    public IActionResult Index()
    {
        if (HttpContext.Session.GetInt32("RoleId") != 1)
            return RedirectToAction("AccessDenied", "Home");
        var stats = lookup.GetDashStats();
        var currentYear = lookup.GetYears().FirstOrDefault(y => y.IsCurrent);
        ViewBag.CurrentYearName = currentYear?.YearName ?? "N/A";

        var overallFeesSummary = feesSvc.GetOverallFeesSummary();
        ViewBag.OverallFeesSummary = overallFeesSummary;
        ViewBag.Birthdays = birthdays.TodayForStaff();

        return View(stats);
    }

    [HttpGet]
    public IActionResult GetPresentStudents()
    {
        var present = attSvc.GetPresentStudentsToday();
        return Json(present.Select(a => new
        {
            studentId = a.StudentId,
            fullName = a.FullName,
            admissionNo = a.AdmissionNo,
            className = a.ClassName,
            sectionName = a.SectionName,
            batchName = a.BatchName,
            medium = a.Medium,
        }));
    }

    // Payments behind the "Fees This Month" card — same rule as the card (payment date in this month,
    // deleted receipts excluded). Admin only, like the dashboard itself.
    [HttpGet]
    public IActionResult FeesThisMonth(string? ym = null)
    {
        if (HttpContext.Session.GetInt32("RoleId") != 1)
            return RedirectToAction("AccessDenied", "Home");
        var month = MonthOf(ym);
        ViewBag.Month = month;
        return View(feesSvc.GetPaymentsOfMonth(month.Year, month.Month));
    }

    /// <summary>Excel of the month on screen.</summary>
    [HttpGet]
    public IActionResult ExportFeesMonth(string? ym = null)
    {
        if (HttpContext.Session.GetInt32("RoleId") != 1)
            return RedirectToAction("AccessDenied", "Home");
        var month = MonthOf(ym);
        var f = SchoolMS.Web.Utils.FinanceExports.MonthFees(feesSvc, month.Year, month.Month, null, null, null);
        return File(f.Bytes, SchoolMS.Web.Utils.XlsxWriter.ContentType, f.Name);
    }

    // "yyyy-MM", the current month when blank or unreadable.
    static DateTime MonthOf(string? ym)
        => DateTime.TryParseExact((ym ?? "") + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
               System.Globalization.DateTimeStyles.None, out var m) && m.Year >= 2000
           ? m : new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

    [HttpGet]
    public IActionResult GetAbsentStudents()
    {
        var absent = attSvc.GetAbsentStudentsToday();
        // Which of them already have the "Absent" notification in the parent's login (sent when attendance was saved).
        Dictionary<int, DateTime> notified;
        try { notified = activityRepo.GetAttendanceNotified(SchoolMS.Domain.ActivityType.Absent, DateTime.Today); }
        catch { notified = new(); }
        return Json(absent.Select(a => new
        {
            notified = notified.ContainsKey(a.StudentId),
            notifiedAt = notified.TryGetValue(a.StudentId, out var at) ? at.ToString("h:mm tt") : "",
            studentId = a.StudentId,
            fullName = a.FullName,
            admissionNo = a.AdmissionNo,
            className = a.ClassName,
            sectionName = a.SectionName,
            batchName = a.BatchName,
            medium = a.Medium,
            phone = a.Phone,
            fatherPhone = a.FatherPhone,
            motherPhone = a.MotherPhone
        }));
    }
}
