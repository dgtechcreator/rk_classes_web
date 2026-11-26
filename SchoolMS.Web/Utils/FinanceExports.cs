using SchoolMS.Domain;
using SchoolMS.Services;

namespace SchoolMS.Web.Utils;

/// <summary>The Excel downloads of the finance screens, shared by the web pages and the mobile API, so both give the same file.
/// Each uses the same service call and rule as the list it is downloaded from.</summary>
public static class FinanceExports
{
    public record ExcelFile(byte[] Bytes, string Name);

    static ExcelFile Build(string name, params XlsxSheet[] sheets)
        => new(XlsxWriter.Write(sheets), $"{Safe(name)}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx");

    static string Safe(string s) => string.Join("_", s.Split(new[] { ' ', '/', '\\', ':', '*', '?', '"', '<', '>', '|', '(', ')', '+', '&', '#' }, StringSplitOptions.RemoveEmptyEntries));

    static string T(string? s) => (s ?? "").Trim();

    // ── Finance dashboard: class-wise totals + every student ─────────────────────
    public static ExcelFile Breakdown(FeesService fees, LookupService lookup)
    {
        var yearId = lookup.GetCurrentYearId() ?? 1;
        List<FinanceAcademicBreakdown> data;
        try { data = fees.GetFinanceGroups(); if (data.Count == 0) data = fees.GetFinanceDashboardAcademic(yearId); }
        catch { data = fees.GetFinanceDashboardAcademic(yearId); }

        var s = new XlsxSheet("Class wise", "Standard", "Medium", "Batch", "Students", "Total fees (after discount)", "Discount", "Collected", "Balance");
        foreach (var r in data)
            s.Add(T(r.ClassName), T(r.SectionName), T(r.BatchName), r.StudentCount, r.TotalFees - r.EstimatedDiscount, r.EstimatedDiscount,
                r.EstimatedCollected, r.TotalFees - r.EstimatedCollected - r.EstimatedDiscount);
        s.Total = new object?[] { "TOTAL", null, null, data.Sum(r => r.StudentCount), data.Sum(r => r.TotalFees - r.EstimatedDiscount),
            data.Sum(r => r.EstimatedDiscount), data.Sum(r => r.EstimatedCollected), data.Sum(r => r.TotalFees - r.EstimatedCollected - r.EstimatedDiscount) };

        return Build("Finance", s, StudentSheet(fees.GetFinanceStudents(null, null, null, true).OrderBy(r => r.FullName).ToList()));
    }

    // ── Finance student list (a dashboard tile or a class row), with the list's search and Due / Paid up filter ─
    public static ExcelFile Students(FeesService fees, string? className, string? batchName, string? sectionName, bool anyBatch,
        bool noMedium, string? status, string? q)
    {
        var rows = fees.GetFinanceStudents(className, batchName, sectionName, anyBatch);
        if (noMedium) rows = rows.Where(r => string.IsNullOrWhiteSpace(r.SectionName)).ToList();
        status = T(status).ToLowerInvariant();
        if (status == "due") rows = rows.Where(r => r.Balance > 0.5m).ToList();
        else if (status == "paid") rows = rows.Where(r => r.Balance <= 0.5m).ToList();
        var words = T(q).ToLowerInvariant().Split(new[] { ' ', ',', '.' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 0) rows = rows.Where(r => { var hay = $"{r.FullName} {r.AdmissionNo}".ToLowerInvariant(); return words.All(hay.Contains); }).ToList();
        rows = status == "due" ? rows.OrderByDescending(r => r.Balance).ToList() : rows.OrderBy(r => r.FullName).ToList();

        var title = string.Join(" ", new[] { T(className), T(sectionName), T(batchName) }.Where(x => x != ""));
        var name = "Fees_" + (title == "" ? "AllStudents" : title) + (status == "due" ? "_Due" : status == "paid" ? "_PaidUp" : "");
        return Build(name, StudentSheet(rows));
    }

    static XlsxSheet StudentSheet(List<FinanceStudentRow> rows)
    {
        var s = new XlsxSheet("Students", "Admission No", "Student", "Standard", "Medium", "Batch", "Fee", "Discount", "Total (after discount)",
            "Collected", "Balance", "Of which old years", "Status", "Student phone", "Father phone", "Mother phone");
        foreach (var r in rows)
            s.Add(r.AdmissionNo, r.FullName, T(r.ClassName), T(r.SectionName), T(r.BatchName), r.TotalFees, r.Discount, r.TotalFees - r.Discount,
                r.Collected, r.Balance, r.PreviousDue, r.TotalFees == 0 ? "Fee not set" : r.Balance > 0.5m ? "Due" : "Paid up",
                r.Phone, r.FatherPhone, r.MotherPhone);
        s.Total = new object?[] { "TOTAL", $"{rows.Count} students", null, null, null, rows.Sum(r => r.TotalFees), rows.Sum(r => r.Discount),
            rows.Sum(r => r.TotalFees - r.Discount), rows.Sum(r => r.Collected), rows.Sum(r => r.Balance), rows.Sum(r => r.PreviousDue) };
        return s;
    }

    // ── Fees of one month (money received), with the app's payment mode / class / search filters ─
    public static ExcelFile MonthFees(FeesService fees, int year, int month, string? mode, string? className, string? q)
    {
        var list = fees.GetPaymentsOfMonth(year, month);
        string ModeOf(FeePayment p) => T(p.PaymentMode) == "" ? "Other" : T(p.PaymentMode);
        string ClassOf(FeePayment p) => T(p.ClassName) == "" ? "No class" : T(p.ClassName);
        if (T(mode) != "") list = list.Where(p => ModeOf(p) == T(mode)).ToList();
        if (T(className) != "") list = list.Where(p => ClassOf(p) == T(className)).ToList();
        var words = T(q).ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 0)
            list = list.Where(p => { var hay = $"{p.StudentName} {p.ReceiptNo} {p.AdmissionNo} {p.PaymentMode}".ToLowerInvariant(); return words.All(hay.Contains); }).ToList();

        var summary = new XlsxSheet("Summary", "Group", "Name", "Payments", "Amount received");
        foreach (var g in list.GroupBy(ModeOf).OrderByDescending(g => g.Sum(p => p.NetAmount)))
            summary.Add("Payment mode", g.Key, g.Count(), g.Sum(p => p.NetAmount));
        int ClassNo(string c) => int.TryParse(new string(c.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 999;
        foreach (var g in list.GroupBy(ClassOf).OrderBy(g => ClassNo(g.Key)).ThenBy(g => g.Key))
            summary.Add("Class", g.Key, g.Count(), g.Sum(p => p.NetAmount));
        summary.Total = new object?[] { "TOTAL", new DateTime(year, month, 1).ToString("MMMM yyyy"), list.Count, list.Sum(p => p.NetAmount) };

        return Build($"Fees_{new DateTime(year, month, 1):MMM_yyyy}", PaymentSheet(list), summary);
    }

    // ── Fees summary / payment history, with its filters (all matching receipts, not only the page on screen) ─
    public static ExcelFile Payments(FeesService fees, string? search, string? month, int? feeType)
    {
        var (list, _) = fees.GetAll(1, 100000, string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            string.IsNullOrWhiteSpace(month) ? null : month, feeType);
        return Build(string.IsNullOrWhiteSpace(month) ? "FeePayments" : "FeePayments_" + month, PaymentSheet(list));
    }

    static XlsxSheet PaymentSheet(List<FeePayment> list)
    {
        var s = new XlsxSheet("Payments", "Receipt No", "Date", "Admission No", "Student", "Standard", "Medium", "Fee type", "Fee month",
            "Payment mode", "Transaction ref", "Amount received", "Discount", "Collected by", "Remarks");
        foreach (var p in list)
            s.Add(p.ReceiptNo, p.PaymentDate.Date, p.AdmissionNo, p.StudentName, T(p.ClassName), T(p.SectionName), p.FeeTypeName, p.Month,
                p.PaymentMode, p.TransactionRef, p.NetAmount, p.Discount, p.CollectorName, p.Remarks);
        s.Total = new object?[] { "TOTAL", null, null, $"{list.Count} payments", null, null, null, null, null, null,
            list.Sum(p => p.NetAmount), list.Sum(p => p.Discount) };
        return s;
    }

    // ── Fees Payment: every student with their fee position, and every receipt ────
    public static ExcelFile AllFees(FeesService fees)
    {
        var students = fees.GetFinanceStudents(null, null, null, true).OrderBy(r => r.ClassName).ThenBy(r => r.SectionName).ThenBy(r => r.FullName).ToList();
        var (all, _) = fees.GetAll(1, 100000, null, null, null);
        var receipts = all.GroupBy(p => p.StudentId).ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.PaymentDate).ThenByDescending(p => p.PaymentId).ToList());

        var s = new XlsxSheet("Students", "Admission No", "Student", "Standard", "Medium", "Batch", "Fee", "Discount", "Total (after discount)",
            "Paid", "Balance", "Status", "Receipts", "Last payment date", "Last payment", "Next due date", "Student phone", "Father phone", "Mother phone");
        foreach (var r in students)
        {
            receipts.TryGetValue(r.StudentId, out var mine);
            var last = mine?.FirstOrDefault();
            s.Add(r.AdmissionNo, r.FullName, T(r.ClassName), T(r.SectionName), T(r.BatchName), r.TotalFees, r.Discount, r.TotalFees - r.Discount,
                r.Collected, r.Balance, r.TotalFees == 0 ? "Fee not set" : r.Balance > 0.5m ? "Due" : "Paid up",
                mine?.Count ?? 0, last?.PaymentDate.Date, last?.NetAmount, last?.DueDate?.Date, r.Phone, r.FatherPhone, r.MotherPhone);
        }
        s.Total = new object?[] { "TOTAL", $"{students.Count} students", null, null, null, students.Sum(r => r.TotalFees), students.Sum(r => r.Discount),
            students.Sum(r => r.TotalFees - r.Discount), students.Sum(r => r.Collected), students.Sum(r => r.Balance) };

        // every receipt, student by student (receipts of students who have left are listed too)
        var payments = PaymentSheet(all.OrderBy(p => p.StudentName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.PaymentDate).ThenBy(p => p.PaymentId).ToList());
        return Build("Fees_AllStudents_AllPayments", s, payments);
    }

    // ── Class-wise test report ───────────────────────────────────────────────────
    public static ExcelFile ClassTestMarks(MarksService marks, int yearId, int classId, int sectionId, string? batchName)
    {
        var report = marks.GetClassReport(yearId, classId, sectionId);
        var rows = report.Students.Where(r => T(batchName) == "" || r.Student.BatchName == T(batchName)).ToList();
        var oldest = report.Papers.OrderBy(p => p.TestDate).ThenBy(p => p.SubjectName).ToList();

        var headers = new List<string> { "Rank", "Roll", "Admission No", "Student", "Batch" };
        headers.AddRange(oldest.Select(p => $"{p.SubjectName} - {p.ExamName}{(p.TestDate == null ? "" : $" ({p.TestDate:dd MMM})")} /{p.MaxMarks}"));
        headers.AddRange(new[] { "Total", "Out of", "Percentage", "Tests given", "Tests missed" });
        var s = new XlsxSheet("Students", headers.ToArray());
        foreach (var r in rows)
        {
            var cells = new List<object?> { r.Rank, r.Student.RollNo, r.Student.AdmissionNo, r.Student.FullName, r.Student.BatchName };
            cells.AddRange(oldest.Select(p => !r.Marks.TryGetValue(p.Key, out var m) ? null : m.HasValue ? (object)m.Value : "AB"));
            cells.AddRange(new object?[] { r.Obtained, r.OutOf, r.Percentage, r.Given, r.Missed });
            s.Add(cells.ToArray());
        }

        var t = new XlsxSheet("Tests", "Date", "Subject", "Test", "Max marks", "Appeared", "Absent", "Average", "Highest", "Topper");
        foreach (var p in oldest)
            t.Add(p.TestDate?.Date, p.SubjectName, p.ExamName, p.MaxMarks, p.Appeared, p.Absent, p.Average, p.Highest, p.Topper);

        var first = report.Students.FirstOrDefault()?.Student;
        return Build($"TestReport_{first?.ClassName}_{first?.SectionName}_{T(batchName)}", s, t);
    }

    // ── Fees due ledger (all matching entries, not only the page on screen) ───────
    public static ExcelFile FeesDue(FeeStructureService structures, int? yearId, int? classId, int? sectionId, int? feeTypeId, string? status)
    {
        var rows = structures.GetFeesLedger(yearId, classId, sectionId, feeTypeId, status);
        var s = new XlsxSheet("Fees due", "Admission No", "Roll", "Student", "Standard", "Medium", "Year", "Fee type", "Fee month", "Due date",
            "Fee", "Additional charges", "Discount", "Paid", "Balance", "Status");
        foreach (var f in rows)
            s.Add(f.AdmissionNo, f.RollNo, f.StudentName, T(f.ClassName), T(f.SectionName), f.YearName, f.FeeTypeName, f.Month, f.DueDate?.Date,
                f.Amount, f.AdditionalFees, f.Discount, f.PaidAmount, f.BalanceAmount, f.Status);
        s.Total = new object?[] { "TOTAL", null, $"{rows.Count} entries", null, null, null, null, null, null,
            rows.Sum(f => f.Amount), rows.Sum(f => f.AdditionalFees), rows.Sum(f => f.Discount), rows.Sum(f => f.PaidAmount), rows.Sum(f => f.BalanceAmount) };
        return Build("FeesDue", s);
    }

    // ── Expenses (incl. paid teacher salary) of the period on screen ──────────────
    public static ExcelFile Expenses(ExpensesService expenses, string? search, int? categoryId, DateTime? from, DateTime? to)
    {
        var items = new List<Expense>();
        ExpenseListResult res;
        int page = 1;
        do
        {
            res = expenses.Query(new ExpenseQuery { Search = search, CategoryId = categoryId, From = from, To = to, Page = page++, PageSize = 500 });
            items.AddRange(res.Items);
        } while (res.Items.Count > 0 && items.Count < res.Total);

        var s = new XlsxSheet("Expenses", "Date", "No", "Category", "Title", "Description", "Vendor", "Bill No", "Payment mode", "Amount", "Entered by");
        foreach (var e in items)
            s.Add(e.ExpenseDate.Date, e.ExpenseNo, e.CategoryName, e.Title, e.Description, e.VendorName, e.BillNo, e.PaymentMode, e.Amount, e.EnteredByName);
        s.Total = new object?[] { "TOTAL", null, null, $"{items.Count} records", null, null, null, null, res.TotalAmount };

        var cat = new XlsxSheet("By category", "Category", "Records", "Amount");
        foreach (var c in res.ByCategory) cat.Add(c.Category, c.Count, c.Amount);
        cat.Total = new object?[] { "TOTAL", res.Total, res.TotalAmount };

        var period = from == null && to == null ? "All" : $"{from:ddMMMyyyy}-{to:ddMMMyyyy}";
        return Build("Expenses_" + period, s, cat);
    }
}
