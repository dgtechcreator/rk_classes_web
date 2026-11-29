using SchoolMS.AI.Query;

namespace SchoolMS.AI.Semantic;

/// <summary>
/// Every report the assistant can produce, with the school's own business rules written once:
/// deleted receipts / expenses never count, pending fees use the Finance rule, rankings count a missed paper as 0 ...
/// All SQL here is constant text. Questions only choose from these names; their values are sent as parameters.
/// </summary>
public static class SchoolCatalog
{
    const string CurrentYearId = "(SELECT TOP 1 YearId FROM AcademicYears WHERE IsCurrent = 1 ORDER BY YearId DESC)";

    static string Txt(string expr) => $"ISNULL(NULLIF(LTRIM(RTRIM({expr})), ''), 'Not set')";

    /// <summary>Student columns shared by every student-related dataset (aliases s, c, sec, b, ay).</summary>
    static string StudentColumns(string cls = "c", string sec = "sec", string bat = "b") => $@"
        s.StudentId AS student_id, s.FullName AS student, ISNULL(s.FatherName, '') AS father_name, ISNULL(s.MotherName, '') AS mother_name,
        s.AdmissionNo AS admission_no, s.RollNo AS roll_no,
        {Txt(cls + ".ClassName")} AS class, {Txt(sec + ".SectionName")} AS medium, {Txt(bat + ".BatchName")} AS batch,
        {Txt("ay.YearName")} AS academic_year, {Txt("s.Status")} AS student_status,
        CASE WHEN s.AcademicYearId = {CurrentYearId} THEN 'Yes' ELSE 'No' END AS current_year,
        {Txt("s.Gender")} AS gender";

    const string StudentJoins = @"
        LEFT JOIN Classes c ON c.ClassId = s.ClassId
        LEFT JOIN Sections sec ON sec.SectionId = s.SectionId
        LEFT JOIN Batches b ON b.BatchId = s.BatchId
        LEFT JOIN AcademicYears ay ON ay.YearId = s.AcademicYearId";

    static List<Field> StudentFields(params Field[] more)
    {
        var list = new List<Field>
        {
            new("student", "Student") { Groupable = true, Companions = new[] { "student_id", "father_name", "mother_name", "admission_no" } },
            new("student_id", "Student Id", FieldType.Number) { Hidden = true },
            new("father_name", "Father Name") { Hidden = true },
            new("mother_name", "Mother Name") { Hidden = true },
            new("admission_no", "Admission No"),
            new("roll_no", "Roll No"),
            new("class", "Class") { Groupable = true },
            new("medium", "Medium") { Groupable = true },
            new("batch", "Batch") { Groupable = true },
            new("academic_year", "Academic Year") { Groupable = true },
            new("student_status", "Student Status") { Groupable = true },
            new("current_year", "Current Year") { Hidden = true },
            new("gender", "Gender") { Groupable = true },
        };
        list.AddRange(more);
        return list;
    }

    static readonly DefaultFilter ActiveStudents =
        new("active", "student_status", "eq", "Active", "Sirf active students");

    static readonly DefaultFilter ThisYear =
        new("year", "current_year", "eq", "Yes", "Current academic year") { OverriddenBy = new[] { "academic_year", "student_id" } };

    static Metric Count(string key, string label) => new(key, label, "COUNT(*)");
    static Metric Sum(string key, string label, string column, FieldType type = FieldType.Money) => new(key, label, $"ISNULL(SUM({column}), 0)", type);
    static Metric Students(string label = "Students") => new("students", label, "COUNT(DISTINCT student_id)") { Additive = false };
    static Metric CountIf(string key, string label, string condition) => new(key, label, $"ISNULL(SUM(CASE WHEN {condition} THEN 1 ELSE 0 END), 0)");

    /// <summary>"Additional Charges: x" parts typed in payment remarks, one total per student (same rule as the Finance screens).</summary>
    const string ChargesSql = @"
        SELECT fp.StudentId,
               SUM(ISNULL(TRY_CONVERT(DECIMAL(18,2), REPLACE(REPLACE(REPLACE(LTRIM(RTRIM(SUBSTRING(p.value, CHARINDEX('Additional Charges:', p.value) + 19, 50))),
                   NCHAR(8377), ''), ',', ''), ' ', '')), 0)) AS Charges
        FROM FeePayments fp
        CROSS APPLY STRING_SPLIT(CAST(fp.Remarks AS NVARCHAR(MAX)), '|') p
        WHERE fp.IsDeleted = 0 AND fp.Remarks LIKE '%Additional Charges:%' AND p.value LIKE '%Additional Charges:%'
        GROUP BY fp.StudentId";

    static Dataset Collections() => new()
    {
        Key = "collections",
        Title = "Fee Collection",
        Description = "Fee payments / receipts actually received (money collected), by payment date. Use for collection, received, receipts, payment mode, who collected.",
        Rights = new[] { "fee_collection", "finance_view" },
        Rule = "Deleted receipts nahi gine gaye. Collected = net amount (Dashboard 'Fees This Month' wala rule).",
        DateField = "date",
        DefaultSort = new SortSpec("date", true),
        Defaults = { ActiveStudents },
        Source = (_, _) => $@"
            SELECT CAST(fp.PaymentDate AS DATE) AS [date], fp.ReceiptNo AS receipt_no, {StudentColumns()},
                   {Txt("fp.PaymentMode")} AS payment_mode, {Txt("ft.TypeName")} AS fee_type, {Txt("u.FullName")} AS collected_by,
                   ISNULL(fp.Amount, 0) AS amount, ISNULL(fp.Discount, 0) AS discount, ISNULL(fp.LateFine, 0) AS late_fine,
                   ISNULL(fp.NetAmount, fp.Amount) AS net_amount, fp.Remarks AS remarks
            FROM FeePayments fp
            INNER JOIN Students s ON s.StudentId = fp.StudentId {StudentJoins}
            LEFT JOIN FeeTypes ft ON ft.FeeTypeId = fp.FeeTypeId
            LEFT JOIN Users u ON u.UserId = fp.CollectedBy
            WHERE fp.IsDeleted = 0",
        Fields = StudentFields(
            new("date", "Date", FieldType.Date),
            new("receipt_no", "Receipt No"),
            new("payment_mode", "Payment Mode") { Groupable = true },
            new("fee_type", "Fee Type") { Groupable = true },
            new("collected_by", "Collected By") { Groupable = true },
            new("amount", "Amount", FieldType.Money),
            new("discount", "Discount", FieldType.Money),
            new("late_fine", "Late Fine", FieldType.Money),
            new("net_amount", "Net Received", FieldType.Money),
            new("remarks", "Remarks")),
        Metrics = new()
        {
            Sum("collected", "Collected", "net_amount"),
            Count("receipts", "Receipts"),
            Students("Students Paid"),
            Sum("discount_total", "Discount", "discount"),
            Sum("late_fine_total", "Late Fine", "late_fine"),
            new("average", "Average Receipt", "CAST(ISNULL(AVG(net_amount), 0) AS DECIMAL(18,2))", FieldType.Money) { Additive = false },
        },
        DefaultMetrics = new[] { "collected", "receipts", "students" },
        DetailColumns = new[] { "date", "receipt_no", "student", "class", "batch", "payment_mode", "net_amount", "collected_by" },
    };

    static Dataset FeeDues() => new()
    {
        Key = "fee_dues",
        Title = "Fees Position (Total / Paid / Pending)",
        Description = "Current fee position of each active student of the current year: total fees, paid, discount, pending balance, defaulters, parent phones. With a date range, paid_in_period shows money paid inside it.",
        Rights = new[] { "fee_collection", "fees_due", "finance_view" },
        Rule = "Finance wala rule: balance = Total fees (+ additional charges) − Paid − Discount. Current year ke active students.",
        DateHandledBySource = true,
        DefaultSort = new SortSpec("balance", true),
        Source = (spec, add) =>
        {
            var period = spec.DateRange == null ? "" :
                $" AND p.PaymentDate >= {add(spec.DateRange.From)} AND p.PaymentDate < {add(spec.DateRange.To.AddDays(1))}";
            return $@"
            SELECT x.*,
                   x.total_fees - x.paid - x.discount AS balance,
                   CASE WHEN x.total_fees <= 0 THEN 'Fee not set' WHEN x.total_fees - x.paid - x.discount <= 0 THEN 'Paid'
                        WHEN x.paid > 0 THEN 'Partial' ELSE 'Unpaid' END AS fee_status,
                   CASE WHEN x.total_fees - x.paid - x.discount <= 0 OR x.previous_fees - x.paid - x.discount <= 0 THEN 0
                        WHEN x.previous_fees - x.paid - x.discount < x.total_fees - x.paid - x.discount THEN x.previous_fees - x.paid - x.discount
                        ELSE x.total_fees - x.paid - x.discount END AS previous_due
            FROM (
                SELECT {StudentColumns()}, s.Phone AS phone, s.FatherPhone AS father_phone, s.MotherPhone AS mother_phone,
                       ISNULL(f.Fees, 0) + CASE WHEN ISNULL(f.Fees, 0) > 0 THEN ISNULL(ch.Charges, 0) ELSE 0 END AS total_fees,
                       ISNULL(pf.PreviousFees, 0) AS previous_fees,
                       ISNULL(pay.Paid, 0) AS paid,
                       ISNULL(pay.Discount, 0) + ISNULL(s.AgreedDiscount, 0) AS discount,
                       pay.LastPayment AS last_payment,
                       ISNULL((SELECT SUM(p.Amount) FROM FeePayments p WHERE p.StudentId = s.StudentId AND p.IsDeleted = 0{period}), 0) AS paid_in_period
                FROM Students s {StudentJoins}
                OUTER APPLY (
                    SELECT SUM(sf.Amount) AS Fees FROM StudentFees sf
                    WHERE sf.StudentId = s.StudentId AND sf.IsActive = 1) f
                OUTER APPLY (
                    SELECT SUM(sf.Amount) AS PreviousFees
                    FROM StudentFees sf INNER JOIN AcademicYears fy ON fy.YearId = sf.AcademicYearId
                    WHERE sf.StudentId = s.StudentId AND sf.IsActive = 1
                      AND TRY_CAST(LEFT(LTRIM(fy.YearName), 4) AS INT) < TRY_CAST(LEFT(LTRIM(ay.YearName), 4) AS INT)) pf
                OUTER APPLY (
                    SELECT SUM(fp.Amount) AS Paid, SUM(fp.Discount) AS Discount, CAST(MAX(fp.PaymentDate) AS DATE) AS LastPayment
                    FROM FeePayments fp WHERE fp.StudentId = s.StudentId AND fp.IsDeleted = 0) pay
                LEFT JOIN ({ChargesSql}) ch ON ch.StudentId = s.StudentId
                WHERE s.Status = 'Active' AND s.AcademicYearId = {CurrentYearId}
            ) x";
        },
        Fields = StudentFields(
            new("phone", "Phone"), new("father_phone", "Father Phone"), new("mother_phone", "Mother Phone"),
            new("total_fees", "Total Fees", FieldType.Money),
            new("previous_fees", "Previous Years Fees", FieldType.Money),
            new("paid", "Paid", FieldType.Money),
            new("discount", "Discount", FieldType.Money),
            new("balance", "Pending", FieldType.Money),
            new("previous_due", "Old Years Due", FieldType.Money),
            new("fee_status", "Fee Status") { Groupable = true },
            new("last_payment", "Last Payment", FieldType.Date),
            new("paid_in_period", "Paid In Period", FieldType.Money)),
        Metrics = new()
        {
            new("pending", "Pending", "ISNULL(SUM(CASE WHEN balance > 0 THEN balance ELSE 0 END), 0)", FieldType.Money),
            Sum("total", "Total Fees", "total_fees"),
            Sum("paid_total", "Paid", "paid"),
            Sum("discount_total", "Discount", "discount"),
            Count("students", "Students"),
            CountIf("pending_students", "Students With Pending", "balance > 0"),
            new("collection_pct", "Collection %", "CAST(ISNULL(SUM(paid) * 100.0 / NULLIF(SUM(total_fees), 0), 0) AS DECIMAL(9,2))", FieldType.Percent) { Additive = false },
            Sum("previous_due_total", "Old Years Due", "previous_due"),
            new("advance", "Advance", "ISNULL(SUM(CASE WHEN balance < 0 THEN -balance ELSE 0 END), 0)", FieldType.Money),
        },
        DefaultMetrics = new[] { "pending", "total", "paid_total", "pending_students", "advance" },
        DetailColumns = new[] { "student", "class", "batch", "total_fees", "paid", "discount", "balance", "last_payment", "father_phone" },
    };

    static Dataset StudentsData() => new()
    {
        Key = "students",
        Title = "Students",
        Description = "Student master list: admissions (date = admission date), strength, class / medium / batch / gender wise counts, contact details.",
        Rights = new[] { "student_view", "student" },
        Rule = "Default: current academic year ke active students.",
        DateField = "date",
        DefaultSort = new SortSpec("student", false),
        Defaults = { ActiveStudents, ThisYear },
        Source = (_, _) => $@"
            SELECT {StudentColumns()}, CAST(ISNULL(s.AdmissionDate, s.CreatedAt) AS DATE) AS [date], s.DateOfBirth AS dob,
                   s.Phone AS phone, s.FatherPhone AS father_phone, s.MotherPhone AS mother_phone, {Txt("s.City")} AS city,
                   {Txt("s.PreviousSchool")} AS previous_school, ISNULL(s.AgreedDiscount, 0) AS agreed_discount
            FROM Students s {StudentJoins}",
        Fields = StudentFields(
            new("date", "Admission Date", FieldType.Date), new("dob", "Date of Birth", FieldType.Date),
            new("phone", "Phone"), new("father_phone", "Father Phone"), new("mother_phone", "Mother Phone"),
            new("city", "City") { Groupable = true }, new("previous_school", "Previous School") { Groupable = true },
            new("agreed_discount", "Agreed Discount", FieldType.Money)),
        Metrics = new()
        {
            Count("students", "Students"),
            CountIf("boys", "Boys", "gender IN ('Male', 'M', 'Boy')"),
            CountIf("girls", "Girls", "gender IN ('Female', 'F', 'Girl')"),
        },
        DefaultMetrics = new[] { "students", "boys", "girls" },
        DetailColumns = new[] { "student", "admission_no", "class", "medium", "batch", "gender", "date", "father_phone" },
    };

    static Dataset Birthdays() => new()
    {
        Key = "birthdays",
        Title = "Birthdays",
        Description = "Birthdays of active students (date = the birthday inside the asked period).",
        Rights = new[] { "student_view", "student" },
        DateField = "date",
        DefaultSort = new SortSpec("date", false),
        Defaults = { ActiveStudents, ThisYear },
        Source = (spec, add) =>
        {
            var from = spec.DateRange?.From ?? DateTime.Today;
            var to = spec.DateRange?.To ?? DateTime.Today;
            var y1 = add(from.Year);
            var y2 = add(Math.Min(to.Year, from.Year + 1));
            return $@"
            SELECT {StudentColumns()}, s.DateOfBirth AS dob, CAST(DATEADD(YEAR, y.Yr - YEAR(s.DateOfBirth), s.DateOfBirth) AS DATE) AS [date],
                   y.Yr - YEAR(s.DateOfBirth) AS age, s.Phone AS phone, s.FatherPhone AS father_phone
            FROM Students s {StudentJoins}
            CROSS APPLY (SELECT DISTINCT v.Yr FROM (VALUES (CAST({y1} AS INT)), (CAST({y2} AS INT))) v(Yr)) y
            WHERE s.DateOfBirth IS NOT NULL";
        },
        Fields = StudentFields(new("date", "Birthday", FieldType.Date), new("dob", "Date of Birth", FieldType.Date), new("age", "Turns", FieldType.Number),
            new("phone", "Phone"), new("father_phone", "Father Phone")),
        Metrics = new() { Count("students", "Students") },
        DefaultMetrics = new[] { "students" },
        DetailColumns = new[] { "date", "student", "class", "batch", "age", "phone", "father_phone" },
    };

    static Dataset Attendance() => new()
    {
        Key = "attendance",
        Title = "Student Attendance",
        Description = "Student attendance entries (one per student per lecture): present, absent, late, attendance percentage, by date / class / batch / subject / teacher.",
        Rights = new[] { "attendance_report", "attendance_entry", "attendance_grid" },
        Rule = "Attendance % = Present entries ÷ total entries (Attendance Report wala rule). 'Absent students' = jo us din kisi bhi lecture me present nahi the.",
        DateField = "date",
        DefaultSort = new SortSpec("date", true),
        Defaults = { ActiveStudents, ThisYear },
        Source = (_, _) => $@"
            SELECT a.AttendanceDate AS [date], {StudentColumns()}, s.Phone AS phone, s.FatherPhone AS father_phone,
                   {Txt("a.Status")} AS status, {Txt("a.Subject")} AS subject, {Txt("a.SirName")} AS teacher, a.SessionNo AS lecture_no,
                   {Txt("u.FullName")} AS marked_by,
                   MAX(CASE WHEN a.Status = 'Present' THEN 1 ELSE 0 END) OVER (PARTITION BY a.StudentId, a.AttendanceDate) AS present_that_day
            FROM Attendance a
            INNER JOIN Students s ON s.StudentId = a.StudentId
            LEFT JOIN Classes c ON c.ClassId = ISNULL(a.ClassId, s.ClassId)
            LEFT JOIN Sections sec ON sec.SectionId = ISNULL(a.SectionId, s.SectionId)
            LEFT JOIN Batches b ON b.BatchId = ISNULL(a.BatchId, s.BatchId)
            LEFT JOIN AcademicYears ay ON ay.YearId = s.AcademicYearId
            LEFT JOIN Users u ON u.UserId = a.MarkedBy",
        Fields = StudentFields(
            new("date", "Date", FieldType.Date), new("status", "Status") { Groupable = true },
            new("subject", "Subject") { Groupable = true }, new("teacher", "Teacher") { Groupable = true },
            new("lecture_no", "Lecture No", FieldType.Number), new("marked_by", "Marked By") { Groupable = true },
            new("phone", "Phone"), new("father_phone", "Father Phone"),
            new("present_that_day", "Present That Day", FieldType.Number) { Hidden = true }),
        Metrics = new()
        {
            new("attendance_pct", "Attendance %", "CAST(SUM(CASE WHEN status = 'Present' THEN 1 ELSE 0 END) * 100.0 / NULLIF(COUNT(*), 0) AS DECIMAL(5,1))", FieldType.Percent) { Additive = false },
            new("present_students", "Students Present", "COUNT(DISTINCT CASE WHEN status = 'Present' THEN student_id END)") { Additive = false },
            new("absent_students", "Students Absent", "COUNT(DISTINCT CASE WHEN status = 'Absent' AND present_that_day = 0 THEN student_id END)") { Additive = false },
            CountIf("present", "Present Entries", "status = 'Present'"),
            CountIf("absent", "Absent Entries", "status = 'Absent'"),
            CountIf("late", "Late Entries", "status = 'Late'"),
            Count("entries", "Total Entries"),
        },
        DefaultMetrics = new[] { "attendance_pct", "present_students", "absent_students", "entries" },
        DetailColumns = new[] { "date", "student", "class", "batch", "status", "subject", "teacher", "father_phone" },
    };

    static Dataset Marks() => new()
    {
        Key = "marks",
        Title = "Test Marks",
        Description = "Marks of individual tests: obtained, maximum, percentage, pass/fail, by exam / subject / class / student. date = test date.",
        Rights = new[] { "marks_report", "marks_entry" },
        Rule = "Percentage = obtained ÷ maximum (sirf diye hue papers). Sirf active exams.",
        DateField = "date",
        DefaultSort = new SortSpec("date", true),
        Defaults = { ActiveStudents },
        Source = (_, _) => $@"
            SELECT CAST(ISNULL(e.TestDate, tm.EnteredAt) AS DATE) AS [date], {StudentColumns()},
                   {Txt("e.ExamName")} AS exam, {Txt("sub.SubjectName")} AS subject,
                   tm.MarksObtained AS obtained, ISNULL(tm.MaxMarks, sub.MaxMarks) AS max_marks,
                   CAST(tm.MarksObtained * 100.0 / NULLIF(ISNULL(tm.MaxMarks, sub.MaxMarks), 0) AS DECIMAL(6,2)) AS pct,
                   CASE WHEN tm.MarksObtained >= ISNULL(tm.MaxMarks, sub.MaxMarks) * ISNULL(CAST(sub.PassMarks AS DECIMAL(9,4)) / NULLIF(sub.MaxMarks, 0), 0.35)
                        THEN 'Pass' ELSE 'Fail' END AS result
            FROM TestMarks tm
            INNER JOIN Students s ON s.StudentId = tm.StudentId {StudentJoins}
            INNER JOIN Exams e ON e.ExamId = tm.ExamId AND ISNULL(e.IsActive, 1) = 1
            LEFT JOIN Subjects sub ON sub.SubjectId = tm.SubjectId
            WHERE tm.MarksObtained IS NOT NULL",
        Fields = StudentFields(
            new("date", "Test Date", FieldType.Date), new("exam", "Exam") { Groupable = true }, new("subject", "Subject") { Groupable = true },
            new("obtained", "Obtained", FieldType.Number), new("max_marks", "Out Of", FieldType.Number),
            new("pct", "Percentage", FieldType.Percent), new("result", "Result") { Groupable = true }),
        Metrics = new()
        {
            new("avg_pct", "Average %", "CAST(ISNULL(SUM(obtained) * 100.0 / NULLIF(SUM(max_marks), 0), 0) AS DECIMAL(6,2))", FieldType.Percent) { Additive = false },
            Students(),
            Count("papers", "Marks Entries"),
            new("highest_pct", "Highest %", "MAX(pct)", FieldType.Percent) { Additive = false },
            new("lowest_pct", "Lowest %", "MIN(pct)", FieldType.Percent) { Additive = false },
            CountIf("passed", "Pass Entries", "result = 'Pass'"),
            CountIf("failed", "Fail Entries", "result = 'Fail'"),
            Sum("obtained_total", "Obtained", "obtained", FieldType.Number),
            Sum("max_total", "Out Of", "max_marks", FieldType.Number),
        },
        DefaultMetrics = new[] { "avg_pct", "students", "papers" },
        DetailColumns = new[] { "date", "student", "class", "exam", "subject", "obtained", "max_marks", "pct", "result" },
    };

    static Dataset Rankings() => new()
    {
        Key = "rankings",
        Title = "Top Students (Ranking)",
        Description = "Overall ranking / toppers: percentage over the full class total (a missed paper counts 0). Filters: class, medium, batch, subject, academic_year. No date or exam filter.",
        Rights = new[] { "marks_topstudents", "marks_report" },
        Rule = "Top Students wala rule: percentage poore class total par, chhoota hua paper = 0. Rank class ke andar.",
        DefaultSort = new SortSpec("pct", true),
        Source = (spec, add) =>
        {
            string Cond(string field, Func<string, string> sql)
            {
                var f = spec.Filters.FirstOrDefault(x => x.Field == field && x.Op is "eq" or "in");
                if (f == null || f.Values.Count == 0) return "";
                var names = string.Join(", ", f.Values.Select(v => add(v)));
                return sql(names);
            }
            var subject = Cond("subject", n => $" AND tm.SubjectId IN (SELECT SubjectId FROM Subjects WHERE LTRIM(RTRIM(SubjectName)) IN ({n}))");
            var year = Cond("academic_year", n => $" AND e.AcademicYearId IN (SELECT YearId FROM AcademicYears WHERE LTRIM(RTRIM(YearName)) IN ({n}))");
            var medium = Cond("medium", n => $" AND st.SectionId IN (SELECT SectionId FROM Sections WHERE LTRIM(RTRIM(SectionName)) IN ({n}))");
            return $@"
            SELECT {StudentColumns()}, t.obtained, cm.total_max,
                   CAST(t.obtained * 100.0 / NULLIF(cm.total_max, 0) AS DECIMAL(6,2)) AS pct,
                   RANK() OVER (PARTITION BY s.ClassId ORDER BY CAST(t.obtained * 100.0 / NULLIF(cm.total_max, 0) AS DECIMAL(6,2)) DESC) AS class_rank
            FROM Students s {StudentJoins}
            INNER JOIN (
                SELECT tm.StudentId, SUM(ISNULL(tm.MarksObtained, 0)) AS obtained
                FROM TestMarks tm INNER JOIN Exams e ON e.ExamId = tm.ExamId
                WHERE e.IsActive = 1 AND tm.MarksObtained IS NOT NULL{subject}{year}
                GROUP BY tm.StudentId) t ON t.StudentId = s.StudentId
            INNER JOIN (
                SELECT p.ClassId, SUM(CAST(p.MaxMarks AS DECIMAL(10,2))) AS total_max
                FROM (SELECT st.ClassId, tm.ExamId, tm.SubjectId, MAX(tm.MaxMarks) AS MaxMarks
                      FROM TestMarks tm
                      INNER JOIN Students st ON st.StudentId = tm.StudentId
                      INNER JOIN Exams e ON e.ExamId = tm.ExamId
                      WHERE st.Status = 'Active' AND e.IsActive = 1 AND tm.MarksObtained IS NOT NULL{subject}{year}{medium}
                      GROUP BY st.ClassId, tm.ExamId, tm.SubjectId) p
                GROUP BY p.ClassId) cm ON cm.ClassId = s.ClassId
            WHERE s.Status = 'Active'";
        },
        Fields = StudentFields(
            new("class_rank", "Class Rank", FieldType.Number), new("obtained", "Obtained", FieldType.Number),
            new("total_max", "Out Of", FieldType.Number), new("pct", "Percentage", FieldType.Percent),
            new("subject", "Subject") { Hidden = true }),
        Metrics = new()
        {
            Count("students", "Students"),
            new("avg_pct", "Average %", "CAST(ISNULL(SUM(obtained) * 100.0 / NULLIF(SUM(total_max), 0), 0) AS DECIMAL(6,2))", FieldType.Percent) { Additive = false },
            new("highest_pct", "Highest %", "MAX(pct)", FieldType.Percent) { Additive = false },
        },
        DefaultMetrics = new[] { "students", "highest_pct", "avg_pct" },
        DetailColumns = new[] { "class_rank", "student", "class", "medium", "batch", "obtained", "total_max", "pct" },
    };

    const string SalaryExpenses = @"
            SELECT CAST(COALESCE(tp.PaymentDate, tp.CreatedAt) AS DATE) AS [date], N'SAL-' + CAST(tp.TeacherPaymentId AS NVARCHAR(12)) AS expense_no,
                   N'Teacher Salary' AS category, f.FullName + N' - salary ' + CAST(tp.PaymentMonth AS NVARCHAR(2)) + N'/' + CAST(tp.PaymentYear AS NVARCHAR(4)) AS title,
                   tp.TotalAmount AS amount, ISNULL(tp.PaymentMode, N'Cash') AS payment_mode, f.FullName AS vendor, ISNULL(cu.FullName, 'Not set') AS entered_by,
                   N'Teacher salary' AS source
            FROM TeacherPayments tp
            INNER JOIN Faculty f ON f.FacultyId = tp.FacultyId
            LEFT JOIN Users cu ON cu.UserId = tp.CreatedBy
            WHERE tp.IsPaid = 1 AND ISNULL(tp.IsDeleted, 0) = 0";

    static readonly string GeneralExpenses = $@"
            SELECT CAST(e.ExpenseDate AS DATE) AS [date], e.ExpenseNo AS expense_no, ISNULL(ec.CategoryName, N'Uncategorised') AS category,
                   e.Title AS title, e.Amount AS amount, {Txt("e.PaymentMode")} AS payment_mode, {Txt("e.VendorName")} AS vendor,
                   {Txt("u.FullName")} AS entered_by, N'Expense' AS source
            FROM Expenses e
            LEFT JOIN ExpenseCategories ec ON ec.CategoryId = e.CategoryId
            LEFT JOIN Users u ON u.UserId = e.EnteredBy
            WHERE e.DeletedAt IS NULL";

    static Dataset Expenses() => new()
    {
        Key = "expenses",
        Title = "Expenses",
        Description = "Money spent: general expenses plus paid teacher salaries, by date, category, vendor, payment mode. source = 'Expense' or 'Teacher salary'.",
        Rights = new[] { "expenses_view", "expenses", "finance_view" },
        Rule = "Expenses + paid teacher salary (Expenses page wala rule). Deleted entries nahi gine gaye.",
        DateField = "date",
        DefaultSort = new SortSpec("date", true),
        Source = (_, _) => GeneralExpenses + " UNION ALL " + SalaryExpenses,
        Fields = new()
        {
            new("date", "Date", FieldType.Date), new("expense_no", "No"), new("category", "Category") { Groupable = true },
            new("title", "Title"), new("amount", "Amount", FieldType.Money), new("payment_mode", "Payment Mode") { Groupable = true },
            new("vendor", "Vendor / Paid To") { Groupable = true }, new("entered_by", "Entered By") { Groupable = true },
            new("source", "Type") { Groupable = true },
        },
        Metrics = new()
        {
            Sum("total", "Total Expense", "amount"), Count("entries", "Entries"),
            new("average", "Average", "CAST(ISNULL(AVG(amount), 0) AS DECIMAL(18,2))", FieldType.Money) { Additive = false },
        },
        DefaultMetrics = new[] { "total", "entries" },
        DetailColumns = new[] { "date", "expense_no", "category", "title", "amount", "payment_mode", "vendor" },
    };

    static Dataset IncomeExpense() => new()
    {
        Key = "income_expense",
        Title = "Income vs Expense",
        Description = "Profit report: income (all fee receipts) against expenses and paid salaries, with net = income - expense.",
        Rights = new[] { "finance_view" },
        Rule = "Income = saari fee receipts (net). Expense = expenses + paid salary. Net = Income − Expense.",
        DateField = "date",
        DefaultSort = new SortSpec("date", true),
        Source = (_, _) => $@"
            SELECT CAST(fp.PaymentDate AS DATE) AS [date], N'Income' AS type, {Txt("ft.TypeName")} AS category,
                   fp.ReceiptNo + N' - ' + s.FullName AS title, ISNULL(fp.NetAmount, fp.Amount) AS income, CAST(0 AS DECIMAL(18,2)) AS expense
            FROM FeePayments fp
            INNER JOIN Students s ON s.StudentId = fp.StudentId
            LEFT JOIN FeeTypes ft ON ft.FeeTypeId = fp.FeeTypeId
            WHERE fp.IsDeleted = 0
            UNION ALL
            SELECT x.[date], N'Expense', x.category, x.title, CAST(0 AS DECIMAL(18,2)), x.amount
            FROM ({GeneralExpenses} UNION ALL {SalaryExpenses}) x",
        Fields = new()
        {
            new("date", "Date", FieldType.Date), new("type", "Type") { Groupable = true }, new("category", "Category") { Groupable = true },
            new("title", "Details"), new("income", "Income", FieldType.Money), new("expense", "Expense", FieldType.Money),
        },
        Metrics = new()
        {
            Sum("income_total", "Income", "income"), Sum("expense_total", "Expense", "expense"),
            new("net", "Net (Profit)", "ISNULL(SUM(income), 0) - ISNULL(SUM(expense), 0)", FieldType.Money),
        },
        DefaultMetrics = new[] { "income_total", "expense_total", "net" },
        DetailColumns = new[] { "date", "type", "category", "title", "income", "expense" },
    };

    static Dataset TeacherPayments() => new()
    {
        Key = "teacher_payments",
        Title = "Teacher Payments (Salary)",
        Description = "Teacher salary records: amount, paid / unpaid, salary month (date = first day of salary month).",
        Rights = new[] { "teacher_payment" },
        Rule = "Deleted entries aur inactive staff nahi gine gaye.",
        DateField = "date",
        DefaultSort = new SortSpec("date", true),
        Source = (_, _) => @"
            SELECT DATEFROMPARTS(tp.PaymentYear, tp.PaymentMonth, 1) AS [date], tp.FacultyId AS faculty_id, ISNULL(f.FullName, 'Not set') AS faculty,
                   tp.PaymentType AS payment_type, tp.Rate AS rate, tp.Quantity AS quantity, tp.TotalAmount AS amount,
                   CASE WHEN tp.IsPaid = 1 THEN 'Paid' ELSE 'Unpaid' END AS paid_status, CAST(tp.PaymentDate AS DATE) AS paid_on,
                   tp.PaymentMode AS payment_mode, tp.Remarks AS remarks
            FROM TeacherPayments tp
            LEFT JOIN Faculty f ON f.FacultyId = tp.FacultyId
            WHERE ISNULL(tp.IsDeleted, 0) = 0 AND ISNULL(f.Status, 'Active') = 'Active'",
        Fields = new()
        {
            new("date", "Salary Month", FieldType.Date), new("faculty", "Teacher") { Groupable = true, Companions = new[] { "faculty_id" } },
            new("faculty_id", "Faculty Id", FieldType.Number) { Hidden = true },
            new("payment_type", "Type") { Groupable = true }, new("rate", "Rate", FieldType.Money), new("quantity", "Quantity", FieldType.Number),
            new("amount", "Amount", FieldType.Money), new("paid_status", "Status") { Groupable = true }, new("paid_on", "Paid On", FieldType.Date),
            new("payment_mode", "Payment Mode") { Groupable = true }, new("remarks", "Remarks"),
        },
        Metrics = new()
        {
            Sum("total", "Total Salary", "amount"),
            new("paid_amount", "Paid", "ISNULL(SUM(CASE WHEN paid_status = 'Paid' THEN amount ELSE 0 END), 0)", FieldType.Money),
            new("unpaid_amount", "Unpaid", "ISNULL(SUM(CASE WHEN paid_status = 'Unpaid' THEN amount ELSE 0 END), 0)", FieldType.Money),
            Count("entries", "Entries"),
        },
        DefaultMetrics = new[] { "total", "paid_amount", "unpaid_amount" },
        DetailColumns = new[] { "date", "faculty", "payment_type", "quantity", "amount", "paid_status", "paid_on" },
    };

    static Dataset TeacherAttendance() => new()
    {
        Key = "teacher_attendance",
        Title = "Teacher Attendance",
        Description = "Teachers' teaching sessions: date, in/out time, hours, class, subject, topic.",
        Rights = new[] { "teacher_attendance" },
        Rule = "Deleted entries nahi gine gaye.",
        DateField = "date",
        DefaultSort = new SortSpec("date", true),
        Source = (_, _) => $@"
            SELECT t.AttendanceDate AS [date], t.FacultyId AS faculty_id, ISNULL(f.FullName, 'Not set') AS faculty,
                   {Txt("c.ClassName")} AS class, {Txt("sec.SectionName")} AS medium, {Txt("b.BatchName")} AS batch,
                   {Txt("t.SubjectName")} AS subject, t.Topic AS topic, t.InTime AS in_time, t.OutTime AS out_time, ISNULL(t.TotalHours, 0) AS hours
            FROM TeacherAttendance t
            LEFT JOIN Faculty f ON f.FacultyId = t.FacultyId
            LEFT JOIN Classes c ON c.ClassId = t.ClassId
            LEFT JOIN Sections sec ON sec.SectionId = t.SectionId
            LEFT JOIN Batches b ON b.BatchId = t.BatchId
            WHERE ISNULL(t.IsDeleted, 0) = 0",
        Fields = new()
        {
            new("date", "Date", FieldType.Date), new("faculty", "Teacher") { Groupable = true, Companions = new[] { "faculty_id" } },
            new("faculty_id", "Faculty Id", FieldType.Number) { Hidden = true },
            new("class", "Class") { Groupable = true }, new("medium", "Medium") { Groupable = true }, new("batch", "Batch") { Groupable = true },
            new("subject", "Subject") { Groupable = true }, new("topic", "Topic"), new("in_time", "In"), new("out_time", "Out"),
            new("hours", "Hours", FieldType.Number),
        },
        Metrics = new()
        {
            Sum("hours_total", "Total Hours", "hours", FieldType.Number), Count("sessions", "Sessions"),
            new("teachers", "Teachers", "COUNT(DISTINCT faculty_id)") { Additive = false },
            new("days", "Days", "COUNT(DISTINCT [date])") { Additive = false },
        },
        DefaultMetrics = new[] { "hours_total", "sessions", "teachers" },
        DetailColumns = new[] { "date", "faculty", "class", "subject", "topic", "in_time", "out_time", "hours" },
    };

    static Dataset Lectures() => new()
    {
        Key = "lectures",
        Title = "Lecture Schedule",
        Description = "Scheduled lectures / timetable: date, time, class, subject, teacher, classroom, status (Scheduled, Completed, Cancelled).",
        Rights = new[] { "lecture_schedule", "lecture_summary" },
        Rule = "Deleted lectures nahi gine gaye.",
        DateField = "date",
        DefaultSort = new SortSpec("date", false),
        Source = (_, _) => $@"
            SELECT l.LectureDate AS [date], l.StartTime AS start_time, l.EndTime AS end_time,
                   l.FacultyId AS faculty_id, ISNULL(f.FullName, 'Not set') AS faculty,
                   {Txt("c.ClassName")} AS class, {Txt("sec.SectionName")} AS medium, {Txt("b.BatchName")} AS batch,
                   {Txt("l.SubjectName")} AS subject, l.Topic AS topic, {Txt("l.Status")} AS status, {Txt("r.Name")} AS classroom
            FROM Lectures l
            LEFT JOIN Faculty f ON f.FacultyId = l.FacultyId
            LEFT JOIN Classes c ON c.ClassId = l.ClassId
            LEFT JOIN Sections sec ON sec.SectionId = l.SectionId
            LEFT JOIN Batches b ON b.BatchId = l.BatchId
            LEFT JOIN Classrooms r ON r.ClassroomId = l.ClassroomId
            WHERE l.IsDeleted = 0",
        Fields = new()
        {
            new("date", "Date", FieldType.Date), new("start_time", "Start"), new("end_time", "End"),
            new("faculty", "Teacher") { Groupable = true, Companions = new[] { "faculty_id" } },
            new("faculty_id", "Faculty Id", FieldType.Number) { Hidden = true },
            new("class", "Class") { Groupable = true }, new("medium", "Medium") { Groupable = true }, new("batch", "Batch") { Groupable = true },
            new("subject", "Subject") { Groupable = true }, new("topic", "Topic"), new("status", "Status") { Groupable = true },
            new("classroom", "Classroom") { Groupable = true },
        },
        Metrics = new()
        {
            Count("lectures", "Lectures"), CountIf("completed", "Completed", "status = 'Completed'"),
            CountIf("scheduled", "Scheduled", "status = 'Scheduled'"), CountIf("cancelled", "Cancelled", "status = 'Cancelled'"),
        },
        DefaultMetrics = new[] { "lectures", "completed", "scheduled", "cancelled" },
        DetailColumns = new[] { "date", "start_time", "end_time", "class", "subject", "faculty", "classroom", "status" },
    };

    static Dataset FeeFollowups() => new()
    {
        Key = "fee_followups",
        Title = "Fee Follow-ups",
        Description = "Calls / visits made for pending fees: outcome, promised amount, next follow-up date (next_date).",
        Rights = new[] { "fees_due" },
        DateField = "date",
        DefaultSort = new SortSpec("date", true),
        Source = (_, _) => $@"
            SELECT CAST(x.FollowupAt AS DATE) AS [date], {StudentColumns()}, s.FatherPhone AS father_phone,
                   {Txt("x.Mode")} AS mode, x.SpokeTo AS spoke_to, {Txt("x.Outcome")} AS outcome, x.Reason AS reason, x.Notes AS notes,
                   ISNULL(x.PromisedAmount, 0) AS promised_amount, x.NextDate AS next_date, {Txt("u.FullName")} AS followed_by
            FROM FeeFollowups x
            INNER JOIN Students s ON s.StudentId = x.StudentId {StudentJoins}
            LEFT JOIN Users u ON u.UserId = x.FollowedBy
            WHERE x.IsDeleted = 0",
        Fields = StudentFields(
            new("date", "Date", FieldType.Date), new("father_phone", "Father Phone"), new("mode", "Mode") { Groupable = true },
            new("spoke_to", "Spoke To"), new("outcome", "Outcome") { Groupable = true }, new("reason", "Reason"), new("notes", "Notes"),
            new("promised_amount", "Promised", FieldType.Money), new("next_date", "Next Follow-up", FieldType.Date),
            new("followed_by", "Done By") { Groupable = true }),
        Metrics = new() { Count("followups", "Follow-ups"), Students(), Sum("promised_total", "Promised Amount", "promised_amount") },
        DefaultMetrics = new[] { "followups", "students", "promised_total" },
        DetailColumns = new[] { "date", "student", "class", "mode", "outcome", "promised_amount", "next_date", "followed_by" },
    };

    static Dataset StudyFollowups() => new()
    {
        Key = "study_followups",
        Title = "Study Follow-ups",
        Description = "Study related parent calls and oral tests: kind, outcome, subject, result, next date.",
        Rights = new[] { "study_followup" },
        DateField = "date",
        DefaultSort = new SortSpec("date", true),
        Source = (_, _) => $@"
            SELECT CAST(x.FollowupAt AS DATE) AS [date], {StudentColumns()},
                   {Txt("x.Kind")} AS kind, {Txt("x.Mode")} AS mode, {Txt("x.Category")} AS category, {Txt("x.Outcome")} AS outcome,
                   {Txt("x.Subject")} AS subject, x.Topic AS topic, {Txt("x.Result")} AS result, x.Marks AS marks, x.OutOf AS out_of,
                   x.ParentSaid AS parent_said, x.Notes AS notes, x.NextDate AS next_date, {Txt("u.FullName")} AS followed_by
            FROM StudyFollowups x
            INNER JOIN Students s ON s.StudentId = x.StudentId {StudentJoins}
            LEFT JOIN Users u ON u.UserId = x.FollowedBy
            WHERE x.IsDeleted = 0",
        Fields = StudentFields(
            new("date", "Date", FieldType.Date), new("kind", "Kind") { Groupable = true }, new("mode", "Mode") { Groupable = true },
            new("category", "About") { Groupable = true }, new("outcome", "Outcome") { Groupable = true }, new("subject", "Subject") { Groupable = true },
            new("topic", "Topic"), new("result", "Result") { Groupable = true }, new("marks", "Score", FieldType.Number),
            new("out_of", "Out Of", FieldType.Number), new("parent_said", "Parent Said"), new("notes", "Notes"),
            new("next_date", "Next Follow-up", FieldType.Date), new("followed_by", "Done By") { Groupable = true }),
        Metrics = new() { Count("followups", "Follow-ups"), Students() },
        DefaultMetrics = new[] { "followups", "students" },
        DetailColumns = new[] { "date", "student", "class", "kind", "subject", "result", "outcome", "next_date", "followed_by" },
    };

    static Dataset Tasks() => new()
    {
        Key = "tasks",
        Title = "Tasks",
        Description = "To-do tasks: title, priority, status, due date, assigned staff.",
        Rights = Array.Empty<string>(),
        DateField = "date",
        DefaultSort = new SortSpec("date", true),
        Source = (_, _) => $@"
            SELECT CAST(t.DueDate AS DATE) AS [date], t.Title AS title, t.Description AS description, {Txt("t.Priority")} AS priority,
                   {Txt("t.Category")} AS category, CASE WHEN ISNULL(t.IsCompleted, 0) = 1 THEN 'Completed' ELSE 'Pending' END AS status,
                   {Txt("u.FullName")} AS assigned_to, ISNULL(s.FullName, '') AS student_name, CAST(t.CompletedAt AS DATE) AS completed_on
            FROM Tasks t
            LEFT JOIN Users u ON u.UserId = t.UserId
            LEFT JOIN Students s ON s.StudentId = t.StudentId",
        Fields = new()
        {
            new("date", "Due Date", FieldType.Date), new("title", "Task"), new("description", "Description"),
            new("priority", "Priority") { Groupable = true }, new("category", "Category") { Groupable = true },
            new("status", "Status") { Groupable = true }, new("assigned_to", "Assigned To") { Groupable = true },
            new("student_name", "Student"), new("completed_on", "Completed On", FieldType.Date),
        },
        Metrics = new() { Count("tasks", "Tasks"), CountIf("pending", "Pending", "status = 'Pending'"), CountIf("completed", "Completed", "status = 'Completed'") },
        DefaultMetrics = new[] { "tasks", "pending", "completed" },
        DetailColumns = new[] { "date", "title", "priority", "status", "assigned_to", "student_name" },
    };

    static Dataset Faculty() => new()
    {
        Key = "faculty",
        Title = "Faculty / Staff",
        Description = "Teacher and staff list: designation, status, phone, joining date, qualification, salary.",
        Rights = new[] { "faculty_view", "faculty" },
        DateField = "date",
        DefaultSort = new SortSpec("faculty", false),
        Defaults = { new DefaultFilter("active_staff", "status", "eq", "Active", "Sirf active staff") },
        Source = (_, _) => $@"
            SELECT f.FacultyId AS faculty_id, f.FullName AS faculty, f.EmployeeCode AS code, {Txt("d.DesignationName")} AS designation,
                   {Txt("f.Status")} AS status, {Txt("f.Gender")} AS gender, f.Phone AS phone, f.Qualification AS qualification,
                   f.Specialization AS specialization, f.DateOfJoining AS [date], f.Salary AS salary
            FROM Faculty f
            LEFT JOIN Designations d ON d.DesignationId = f.DesignationId
            WHERE f.DeletedAt IS NULL",
        Fields = new()
        {
            new("faculty", "Name") { Groupable = true, Companions = new[] { "faculty_id" } },
            new("faculty_id", "Faculty Id", FieldType.Number) { Hidden = true },
            new("code", "Code"), new("designation", "Designation") { Groupable = true }, new("status", "Status") { Groupable = true },
            new("gender", "Gender") { Groupable = true }, new("phone", "Phone"), new("qualification", "Qualification"),
            new("specialization", "Specialization"), new("date", "Joining Date", FieldType.Date),
            new("salary", "Salary", FieldType.Money) { Rights = new[] { "teacher_payment" } },
        },
        Metrics = new() { Count("staff", "Staff") },
        DefaultMetrics = new[] { "staff" },
        DetailColumns = new[] { "faculty", "code", "designation", "phone", "qualification", "date", "salary", "status" },
    };

    static Dataset Discontinued() => new()
    {
        Key = "discontinued",
        Title = "Discontinued Students",
        Description = "Students who left / were discontinued: date left, reason, fee pending at that time.",
        Rights = new[] { "discontinued_students" },
        Rule = "Wapas liye gaye (reverted) records nahi gine gaye. Fees / attendance chhodne ke din ke hain.",
        DateField = "date",
        DefaultSort = new SortSpec("date", true),
        Source = (_, _) => $@"
            SELECT d.LeftOn AS [date], d.StudentId AS student_id, s.FullName AS student, ISNULL(s.FatherName, '') AS father_name,
                   ISNULL(s.MotherName, '') AS mother_name, s.AdmissionNo AS admission_no,
                   {Txt("d.ClassName")} AS class, {Txt("d.SectionName")} AS medium, {Txt("d.BatchName")} AS batch,
                   {Txt("d.Kind")} AS kind, d.Reason AS reason, d.TotalFees AS total_fees, d.Paid AS paid, d.Pending AS pending,
                   d.AttendancePct AS attendance_pct, d.MarksPct AS marks_pct, d.RecordedByName AS recorded_by
            FROM DiscontinuedStudents d
            LEFT JOIN Students s ON s.StudentId = d.StudentId
            WHERE d.RevertedAt IS NULL",
        Fields = new()
        {
            new("date", "Left On", FieldType.Date), new("student", "Student") { Groupable = true, Companions = new[] { "student_id", "father_name", "mother_name", "admission_no" } },
            new("student_id", "Student Id", FieldType.Number) { Hidden = true }, new("father_name", "Father Name") { Hidden = true },
            new("mother_name", "Mother Name") { Hidden = true }, new("admission_no", "Admission No"),
            new("class", "Class") { Groupable = true }, new("medium", "Medium") { Groupable = true }, new("batch", "Batch") { Groupable = true },
            new("kind", "Type") { Groupable = true }, new("reason", "Reason") { Groupable = true },
            new("total_fees", "Total Fees", FieldType.Money), new("paid", "Paid", FieldType.Money), new("pending", "Pending", FieldType.Money),
            new("attendance_pct", "Attendance %", FieldType.Percent), new("marks_pct", "Marks %", FieldType.Percent), new("recorded_by", "Recorded By"),
        },
        Metrics = new() { Count("students", "Students"), Sum("pending_total", "Pending Fees", "pending") },
        DefaultMetrics = new[] { "students", "pending_total" },
        DetailColumns = new[] { "date", "student", "class", "batch", "kind", "reason", "pending" },
    };

    static Dataset Logins() => new()
    {
        Key = "logins",
        Title = "Login Activity",
        Description = "Who logged in to the website / app and when, successful or failed.",
        Rights = Array.Empty<string>(),
        DateField = "date",
        DefaultSort = new SortSpec("time", true),
        Source = (_, _) => $@"
            SELECT CAST(l.LoggedAt AS DATE) AS [date], l.LoggedAt AS [time], {Txt("l.AccountType")} AS account_type,
                   ISNULL(l.DisplayName, l.LoginName) AS name, l.LoginName AS login_name, {Txt("l.RoleName")} AS role,
                   CASE WHEN l.Success = 1 THEN 'Success' ELSE 'Failed' END AS result, {Txt("l.Platform")} AS platform
            FROM LoginActivity l",
        Fields = new()
        {
            new("date", "Date", FieldType.Date), new("time", "Time"), new("account_type", "Account Type") { Groupable = true },
            new("name", "Name") { Groupable = true }, new("login_name", "Login"), new("role", "Role") { Groupable = true },
            new("result", "Result") { Groupable = true }, new("platform", "Platform") { Groupable = true },
        },
        Metrics = new() { Count("logins", "Logins"), CountIf("failed", "Failed", "result = 'Failed'") },
        DefaultMetrics = new[] { "logins", "failed" },
        DetailColumns = new[] { "time", "name", "role", "account_type", "result", "platform" },
    };

    public static IReadOnlyList<Dataset> All { get; } = new List<Dataset>
    {
        Collections(), FeeDues(), StudentsData(), Birthdays(), Attendance(), Marks(), Rankings(), Expenses(), IncomeExpense(),
        TeacherPayments(), TeacherAttendance(), Lectures(), FeeFollowups(), StudyFollowups(), Tasks(), Faculty(), Discontinued(), Logins(),
    };

    public static Dataset? Find(string? key) => All.FirstOrDefault(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
}
