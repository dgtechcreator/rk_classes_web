using SchoolMS.DB;
using SchoolMS.Domain;
using Microsoft.Data.SqlClient;
using System.Data;
using G = SchoolMS.DB.CommonConnectivity;

namespace SchoolMS.Repository;

public class FeesRepo(CommonConnectivity db)
{
    public (List<FeePayment> data, int total) GetAll(int pg, int ps, string? search, string? month, int? ft)
    {
        var op = new SqlParameter("@TotalCount", SqlDbType.Int) { Direction = ParameterDirection.Output };
        var data = db.ReadPaged("sp_GetFeePayments", new() {
            {"@PageNo",pg}, {"@PageSize",ps}, {"@Search",search}, {"@Month",month}, {"@FeeTypeId",ft}
        }, MapFee, op);
        return (data, op.Value is DBNull ? 0 : Convert.ToInt32(op.Value));
    }

    public int Save(int sid, int? ftId, decimal amt, decimal disc, decimal fine, DateTime date, string mode, string? txRef, int? yrId, string? month, string? remarks, int by, DateTime? dueDate=null)
        => db.ExecOut("sp_SaveFeePayment", new() {
            {"@StudentId",sid}, {"@FeeTypeId",(object?)ftId ?? DBNull.Value}, {"@Amount",amt},
            {"@Discount",disc}, {"@LateFine",fine}, {"@PaymentDate",date},
            {"@PaymentMode",mode}, {"@TransactionRef",txRef}, {"@AcademicYearId",yrId},
            {"@Month",month}, {"@Remarks",remarks}, {"@CollectedBy",by}, {"@DueDate",(object?)dueDate ?? DBNull.Value}
        }, "@NewPaymentId");

    // ── Previous dues (dues of earlier years, typed in by staff) ────────────────────────────────
    // The money is kept as ONE ordinary StudentFees row of an EARLIER academic year (hidden head, Status 'Carried'), so every total -
    // student balance, Finance dashboard, parent view, receipts - picks it up without any other change. StudentPreviousDues only
    // remembers the note, who typed it and when.
    const string PrevDuesSchema = @"
IF OBJECT_ID('dbo.StudentPreviousDues', 'U') IS NULL
    CREATE TABLE dbo.StudentPreviousDues (
        StudentId INT NOT NULL CONSTRAINT PK_StudentPreviousDues PRIMARY KEY,
        Amount    DECIMAL(10,2) NOT NULL,
        Note      NVARCHAR(500) NULL,
        UpdatedBy INT NULL,
        UpdatedAt DATETIME NOT NULL CONSTRAINT DF_StudentPreviousDues_At DEFAULT GETDATE()
    );";

    public PreviousDuesEntry GetPreviousDues(int studentId)
    {
        try
        {
            db.ExecSql(PrevDuesSchema, new());
            return db.SqlP(@"SELECT p.Amount, p.Note, p.UpdatedAt, u.FullName AS ByName
                             FROM StudentPreviousDues p LEFT JOIN Users u ON u.UserId = p.UpdatedBy WHERE p.StudentId = @S",
                new() { { "@S", studentId } },
                r => new PreviousDuesEntry { Amount = G.G<decimal>(r, "Amount"), Note = G.G<string>(r, "Note"),
                                             UpdatedAt = G.G<DateTime?>(r, "UpdatedAt"), UpdatedByName = G.G<string>(r, "ByName") })
                .FirstOrDefault() ?? new PreviousDuesEntry();
        }
        catch { return new PreviousDuesEntry(); }
    }

    /// <summary>Sets the student's carried-forward dues to [amount] (0 clears it). Returns an error text, or null on success.</summary>
    public string? SetPreviousDues(int studentId, decimal amount, string? note, int by)
    {
        db.ExecSql(PrevDuesSchema, new());
        try
        {
            db.ExecSql(@"
SET XACT_ABORT ON;
BEGIN TRAN;
DECLARE @cls INT, @sec INT, @stuYear NVARCHAR(50), @yr INT, @st INT, @ft INT;
SELECT @cls = s.ClassId, @sec = s.SectionId, @stuYear = y.YearName
FROM Students s LEFT JOIN AcademicYears y ON y.YearId = s.AcademicYearId WHERE s.StudentId = @S;
IF @cls IS NULL OR @sec IS NULL RAISERROR('The student has no class / medium yet.', 16, 1);

-- the latest academic year that starts BEFORE the student's year (ids are not in date order, so by name)
SELECT TOP 1 @yr = YearId FROM AcademicYears
WHERE TRY_CAST(LEFT(LTRIM(YearName), 4) AS INT) < TRY_CAST(LEFT(LTRIM(@stuYear), 4) AS INT)
ORDER BY TRY_CAST(LEFT(LTRIM(YearName), 4) AS INT) DESC;
IF @yr IS NULL RAISERROR('There is no earlier academic year. Add the earlier year in Masters > Academic Years first.', 16, 1);

SELECT TOP 1 @st = StructureId FROM FeeStructure WHERE AcademicYearId = @yr AND ClassId = @cls AND SectionId = @sec AND Remarks = 'PREVIOUS_DUES';
IF @st IS NULL
BEGIN
    SELECT TOP 1 @ft = t.FeeTypeId FROM FeeTypes t
    WHERE NOT EXISTS (SELECT 1 FROM FeeStructure f WHERE f.AcademicYearId = @yr AND f.ClassId = @cls AND f.SectionId = @sec AND f.FeeTypeId = t.FeeTypeId)
    ORDER BY t.FeeTypeId;
    IF @ft IS NULL RAISERROR('No free fee type to hold the previous dues.', 16, 1);
    INSERT INTO FeeStructure (AcademicYearId, ClassId, SectionId, FeeTypeId, Amount, DueDay, IsMonthly, Remarks, IsActive, CreatedBy)
    VALUES (@yr, @cls, @sec, @ft, 0, 10, 0, 'PREVIOUS_DUES', 0, @By);   -- IsActive = 0: a hidden holder, never applied to other students
    SET @st = SCOPE_IDENTITY();
END

IF EXISTS (SELECT 1 FROM StudentFees WHERE StudentId = @S AND StructureId = @st)
    UPDATE StudentFees
    SET Amount = @Amt, Status = 'Carried', IsCustomAmount = 1,
        IsActive = CASE WHEN @Amt > 0 THEN 1 ELSE 0 END,
        DeactivatedAt = CASE WHEN @Amt > 0 THEN NULL ELSE GETDATE() END,
        DeactivatedReason = CASE WHEN @Amt > 0 THEN NULL ELSE 'Previous dues cleared' END
    WHERE StudentId = @S AND StructureId = @st;
ELSE IF @Amt > 0
    INSERT INTO StudentFees (StudentId, StructureId, AcademicYearId, FeeTypeId, Amount, Status, IsCustomAmount)
    SELECT @S, @st, @yr, FeeTypeId, @Amt, 'Carried', 1 FROM FeeStructure WHERE StructureId = @st;

IF EXISTS (SELECT 1 FROM StudentPreviousDues WHERE StudentId = @S)
    UPDATE StudentPreviousDues SET Amount = @Amt, Note = @Note, UpdatedBy = @By, UpdatedAt = GETDATE() WHERE StudentId = @S;
ELSE
    INSERT INTO StudentPreviousDues (StudentId, Amount, Note, UpdatedBy) VALUES (@S, @Amt, @Note, @By);
COMMIT;",
                new() { { "@S", studentId }, { "@Amt", amount }, { "@Note", string.IsNullOrWhiteSpace(note) ? null : note.Trim() }, { "@By", by > 0 ? by : (object?)null } });
            return null;
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) { return ex.Message; }
    }

    public FeePayment? GetById(int paymentId)
    {
        var l = db.Sql($@"SELECT fp.*,s.FullName AS StudentName,s.AdmissionNo,s.RollNo,
            s.Phone AS StudentPhone,s.FatherPhone,s.Email AS StudentEmail,s.Address AS StudentAddress,
            c.ClassName,sec.SectionName,b.BatchName,ft.TypeName AS FeeTypeName,u.FullName AS CollectorName
            FROM FeePayments fp
            LEFT JOIN Students s   ON s.StudentId  = fp.StudentId
            LEFT JOIN Classes  c   ON c.ClassId    = s.ClassId
            LEFT JOIN Sections sec ON sec.SectionId= s.SectionId
            LEFT JOIN Batches  b   ON b.BatchId    = s.BatchId
            LEFT JOIN FeeTypes ft  ON ft.FeeTypeId = fp.FeeTypeId
            LEFT JOIN Users    u   ON u.UserId     = fp.CollectedBy
            WHERE fp.PaymentId={paymentId}", MapFee);
        return l.FirstOrDefault();
    }

    public void UpdateRemarks(int paymentId, string? remarks)
        => db.ExecSql("UPDATE FeePayments SET Remarks=@Remarks WHERE PaymentId=@PaymentId AND IsDeleted=0",
            new() { {"@PaymentId",paymentId}, {"@Remarks",string.IsNullOrWhiteSpace(remarks) ? null : remarks} });

    /// Corrects a saved receipt in place (same receipt no.). NetAmount = Amount, like sp_SaveFeePayment's callers: the
    /// discount is only recorded next to the money received, it is not taken off it again.
    public void UpdatePayment(int paymentId, decimal paid, decimal discount, DateTime date, DateTime? dueDate,
        string mode, string? txRef, string? remarks)
        => db.ExecSql(@"UPDATE FeePayments SET Amount=@Amt, NetAmount=@Amt, Discount=@Disc, PaymentDate=@Date, DueDate=@Due,
                PaymentMode=@Mode, TransactionRef=@Ref, Remarks=@Rem
            WHERE PaymentId=@Id AND IsDeleted=0",
            new() { {"@Id",paymentId}, {"@Amt",paid}, {"@Disc",discount}, {"@Date",date.Date}, {"@Due",dueDate?.Date},
                    {"@Mode",mode}, {"@Ref",string.IsNullOrWhiteSpace(txRef) ? null : txRef.Trim()},
                    {"@Rem",string.IsNullOrWhiteSpace(remarks) ? null : remarks} });

    public void DeletePayment(int paymentId, int deletedBy)
        => db.Exec("sp_DeleteFeePayment", new() { {"@PaymentId",paymentId}, {"@DeletedBy",deletedBy} });

    public void RestorePayment(int paymentId)
        => db.Exec("sp_RestoreFeePayment", new() { {"@PaymentId",paymentId} });

    public List<FeePayment> GetDeletedPayments()
        => db.Read("sp_GetDeletedFeePayments", new(), MapFee);

    // Month collection = every receipt (not deleted) dated in the month, whatever the student's status or academic year
    // today: money received stays counted after the student leaves. LookupRepo's "Fees This Month" card uses the same rule.
    public List<FeePayment> GetPaymentsThisMonth() => PaymentsWhere("MONTH(fp.PaymentDate)=MONTH(GETDATE()) AND YEAR(fp.PaymentDate)=YEAR(GETDATE())");

    /// Same rule for any calendar month (month-wise fees summary).
    public List<FeePayment> GetPaymentsOfMonth(int year, int month)
        => PaymentsWhere($"MONTH(fp.PaymentDate)={month} AND YEAR(fp.PaymentDate)={year}");

    List<FeePayment> PaymentsWhere(string dateFilter)
        => db.Sql($@"SELECT fp.*,s.FullName AS StudentName,s.AdmissionNo,s.RollNo,
            c.ClassName,sec.SectionName,ft.TypeName AS FeeTypeName,u.FullName AS CollectorName
            FROM FeePayments fp
            LEFT JOIN Students s   ON s.StudentId  = fp.StudentId
            LEFT JOIN Classes  c   ON c.ClassId    = s.ClassId
            LEFT JOIN Sections sec ON sec.SectionId= s.SectionId
            LEFT JOIN FeeTypes ft  ON ft.FeeTypeId = fp.FeeTypeId
            LEFT JOIN Users    u   ON u.UserId     = fp.CollectedBy
            WHERE fp.IsDeleted=0 AND {dateFilter}
            ORDER BY fp.PaymentDate DESC, fp.CreatedAt DESC", MapFee);

    public List<FeePayment> GetStudentHistory(int studentId)
        => db.Sql($@"SELECT fp.*,s.FullName AS StudentName,s.AdmissionNo,s.RollNo,
            c.ClassName,sec.SectionName,ft.TypeName AS FeeTypeName,u.FullName AS CollectorName
            FROM FeePayments fp
            LEFT JOIN Students s   ON s.StudentId  = fp.StudentId
            LEFT JOIN Classes  c   ON c.ClassId    = s.ClassId
            LEFT JOIN Sections sec ON sec.SectionId= s.SectionId
            LEFT JOIN FeeTypes ft  ON ft.FeeTypeId = fp.FeeTypeId
            LEFT JOIN Users    u   ON u.UserId     = fp.CollectedBy
            WHERE fp.StudentId={studentId} AND fp.IsDeleted=0
            ORDER BY fp.CreatedAt DESC", MapFee);

    public List<dynamic> GetClassFeesSummary(int classId, int? sectionId)
    {
        var query = $@"
            SELECT
                s.StudentId,
                s.FullName AS StudentName,
                s.AdmissionNo,
                c.ClassName,
                sec.SectionName,
                ISNULL(SUM(CASE WHEN fp.IsDeleted=0 THEN fs.Amount ELSE 0 END), 0) AS TotalFeesOwed,
                ISNULL(SUM(CASE WHEN fp.IsDeleted=0 THEN fp.NetAmount ELSE 0 END), 0) AS TotalCollected,
                ISNULL(SUM(CASE WHEN fp.IsDeleted=0 THEN fp.Discount ELSE 0 END), 0) + ISNULL(MAX(s.AgreedDiscount), 0) AS TotalDiscount,
                ISNULL(SUM(CASE WHEN fp.IsDeleted=0 THEN fs.Amount ELSE 0 END), 0) - ISNULL(SUM(CASE WHEN fp.IsDeleted=0 THEN fp.NetAmount ELSE 0 END), 0) - ISNULL(MAX(s.AgreedDiscount), 0) AS Balance
            FROM Students s
            LEFT JOIN Classes c ON c.ClassId = s.ClassId
            LEFT JOIN Sections sec ON sec.SectionId = s.SectionId
            LEFT JOIN FeeStructure fs ON fs.ClassId = s.ClassId AND (fs.SectionId IS NULL OR fs.SectionId = s.SectionId)
            LEFT JOIN FeePayments fp ON fp.StudentId = s.StudentId AND YEAR(fp.PaymentDate) = YEAR(GETDATE())
            WHERE s.ClassId = {classId} {(sectionId.HasValue ? $"AND s.SectionId = {sectionId}" : "")} AND s.Status = 'Active' AND s.AcademicYearId = {CurrentYear.Id}
            GROUP BY s.StudentId, s.FullName, s.AdmissionNo, c.ClassName, sec.SectionName
            ORDER BY s.FullName
        ";

        return db.Sql(query, r => new {
            StudentId = G.G<int>(r, "StudentId"),
            StudentName = r.StudentName(db, "StudentName") ?? "",
            AdmissionNo = G.G<string>(r, "AdmissionNo") ?? "",
            ClassName = G.G<string>(r, "ClassName") ?? "",
            SectionName = G.G<string>(r, "SectionName") ?? "",
            TotalFeesOwed = G.G<decimal>(r, "TotalFeesOwed"),
            TotalCollected = G.G<decimal>(r, "TotalCollected"),
            TotalDiscount = G.G<decimal>(r, "TotalDiscount"),
            Balance = G.G<decimal>(r, "Balance")
        }).Cast<dynamic>().ToList();
    }

    // Same numbers as the Finance dashboard (sp_GetFinanceDashboardSummary: active students of the current
    // academic year, balance = fees - collected - discount) so the Home card and Finance page always agree.
    public OverallFeesSummary GetOverallFeesSummary()
    {
        var result = db.Read("sp_GetFinanceDashboardSummary", new(), r => new {
            TotalFees = G.G<decimal>(r, "TotalFees"),
            TotalCollected = G.G<decimal>(r, "TotalCollected"),
            TotalDiscount = G.G<decimal>(r, "TotalDiscount"),
            TotalBalance = G.G<decimal>(r, "TotalBalance")
        }).FirstOrDefault();

        if (result == null)
            return new OverallFeesSummary { TotalFeesOwed = 0, TotalCollected = 0, TotalDiscount = 0, Balance = 0 };

        return new OverallFeesSummary {
            TotalFeesOwed = result.TotalFees,
            TotalCollected = result.TotalCollected,
            TotalDiscount = result.TotalDiscount,
            Balance = Math.Max(0, result.TotalBalance)
        };
    }

    public decimal GetTotalAdditionalCharges()
    {
        var query = @"
            SELECT ISNULL(SUM(
                CAST(TRY_CONVERT(DECIMAL(10, 2),
                    REPLACE(
                        REPLACE(
                            REPLACE(
                                TRIM(
                                    SUBSTRING(
                                        Remarks,
                                        CHARINDEX(':', Remarks) + 1,
                                        LEN(Remarks)
                                    )
                                ),
                                '₹', ''
                            ),
                            ',', ''
                        ),
                        ' ', ''
                    )
                ) AS DECIMAL(10, 2))
            ), 0) as TotalCharges
            FROM FeePayments
            WHERE Remarks IS NOT NULL
                AND Remarks LIKE '%Additional Charges:%'
                AND IsDeleted = 0
        ";

        var result = db.Sql(query, r => G.G<decimal>(r, "TotalCharges")).FirstOrDefault();
        return result;
    }

    FeePayment MapFee(SqlDataReader r) => new() {
        PaymentId      = G.G<int>(r,"PaymentId"),
        ReceiptNo      = G.G<string>(r,"ReceiptNo")??"",
        StudentId      = G.G<int>(r,"StudentId"),
        StudentName    = r.StudentName(db, "StudentName"),
        AdmissionNo    = G.G<string>(r,"AdmissionNo"),
        ClassName      = G.G<string>(r,"ClassName"),
        SectionName    = G.G<string>(r,"SectionName"),
        BatchName      = G.G<string>(r,"BatchName"),
        FeeTypeId      = G.G<int?>(r,"FeeTypeId"),
        FeeTypeName    = G.G<string>(r,"FeeTypeName"),
        Amount         = G.G<decimal>(r,"Amount"),
        Discount       = G.G<decimal>(r,"Discount"),
        LateFine       = G.G<decimal>(r,"LateFine"),
        NetAmount      = G.G<decimal>(r,"NetAmount"),
        PaymentDate    = G.G<DateTime>(r,"PaymentDate"),
        DueDate        = G.G<DateTime?>(r,"DueDate"),
        PaymentMode    = G.G<string>(r,"PaymentMode")??"Cash",
        TransactionRef = G.G<string>(r,"TransactionRef"),
        Month          = G.G<string>(r,"Month"),
        Remarks        = G.G<string>(r,"Remarks"),
        CollectorName  = G.G<string>(r,"CollectorName"),
        StudentPhone   = G.G<string>(r,"StudentPhone"),
        FatherPhone    = G.G<string>(r,"FatherPhone"),
        StudentEmail   = G.G<string>(r,"StudentEmail"),
        StudentAddress = G.G<string>(r,"StudentAddress"),
        CreatedAt      = G.G<DateTime>(r,"CreatedAt"),
        IsDeleted      = G.G<bool>(r,"IsDeleted"),
        DeletedAt      = G.G<DateTime?>(r,"DeletedAt"),
        DeletedByName  = G.G<string>(r,"DeletedByName")
    };

    public (int TotalStudents, decimal TotalFees, decimal TotalCollected, decimal TotalDiscount, decimal TotalBalance, decimal CollectionPercentage) GetFinanceDashboardSummary(int? yearId = null)
    {
        var result = db.Read(
            "sp_GetFinanceDashboardSummary",
            new() { { "@AcademicYearId", (object?)yearId ?? DBNull.Value } },
            r => new
            {
                TotalStudents = G.G<int>(r, "TotalStudents"),
                TotalFees = G.G<decimal>(r, "TotalFees"),
                TotalCollected = G.G<decimal>(r, "TotalCollected"),
                TotalDiscount = G.G<decimal>(r, "TotalDiscount"),
                TotalBalance = G.G<decimal>(r, "TotalBalance"),
                CollectionPercentage = G.G<decimal>(r, "CollectionPercentage")
            }
        ).FirstOrDefault();

        if (result == null)
            return (0, 0, 0, 0, 0, 0);

        return (result.TotalStudents, result.TotalFees, result.TotalCollected, result.TotalDiscount, result.TotalBalance, result.CollectionPercentage);
    }

    public List<FinanceAcademicBreakdown> GetFinanceDashboardAcademic(int? yearId = null)
    {
        return db.Read(
            "sp_GetFinanceDashboardAcademic",
            new() { { "@AcademicYearId", (object?)yearId ?? DBNull.Value } },
            MapAcademicData
        );
    }

    /// <summary>Discount agreed at admission (Students.AgreedDiscount). 0 when none - or when SQL/70 has not been run yet.</summary>
    public decimal GetAgreedDiscount(int studentId)
    {
        try
        {
            return db.Sql($"SELECT ISNULL(AgreedDiscount, 0) AS D FROM Students WHERE StudentId = {studentId}",
                r => G.G<decimal>(r, "D")).FirstOrDefault();
        }
        catch { return 0; }
    }

    public (decimal TotalFees, decimal TotalCollected, decimal TotalDiscount) GetStudentFeeDetails(int studentId, int yearId)
    {
        var query = $@"
            SELECT
                COALESCE(SUM(fs.Amount), 0) AS TotalFees,
                COALESCE(SUM(fs.PaidAmount), 0) AS TotalCollected,
                COALESCE(SUM(fs.Discount), 0) AS TotalDiscount
            FROM StudentFees fs
            WHERE fs.StudentId = {studentId} AND fs.AcademicYearId = {yearId} AND fs.IsActive = 1
        ";

        var result = db.Sql(query, r => new
        {
            TotalFees = G.G<decimal>(r, "TotalFees"),
            TotalCollected = G.G<decimal>(r, "TotalCollected"),
            TotalDiscount = G.G<decimal>(r, "TotalDiscount")
        }).FirstOrDefault();

        if (result == null)
            return (0, 0, 0);

        return (result.TotalFees, result.TotalCollected, result.TotalDiscount);
    }

    public List<StudentFeeDetail> GetClassStudentFeeDetails(string className, string batchName)
    {
        return db.Read("sp_GetStudentsByClassAndBatch", new() {
            { "@ClassName", className },
            { "@BatchName", batchName }
        }, r => new StudentFeeDetail
        {
            StudentName = r.StudentName(db) ?? "",
            TotalFees = G.G<decimal>(r, "TotalFees"),
            Discount = G.G<decimal>(r, "Discount"),
            Collected = G.G<decimal>(r, "Collected"),
            Balance = G.G<decimal>(r, "Balance")
        });
    }

    /// Active students of the current academic year with their fee position. When [className] is given the
    /// list is limited to that class + batch (an empty [batchName] means "no batch"); otherwise everyone.
    public List<FinanceStudentRow> GetFinanceStudents(string? className, string? batchName, string? sectionName = null, bool anyBatch = false)
    {
        const string sql = @"
            DECLARE @Yr INT = (SELECT TOP 1 YearId FROM AcademicYears WHERE IsCurrent = 1 ORDER BY YearId DESC);
            SELECT s.StudentId, s.FullName, s.AdmissionNo,
                   ISNULL(s.Phone,'') AS Phone, ISNULL(s.FatherPhone,'') AS FatherPhone, ISNULL(s.MotherPhone,'') AS MotherPhone,
                   LTRIM(RTRIM(ISNULL(c.ClassName,''))) AS ClassName,
                   LTRIM(RTRIM(ISNULL(sec.SectionName,''))) AS SectionName,
                   LTRIM(RTRIM(ISNULL(b.BatchName,''))) AS BatchName,
                   ISNULL((SELECT SUM(sf.Amount) FROM StudentFees sf WHERE sf.StudentId = s.StudentId AND sf.IsActive = 1), 0) AS TotalFees,
                   ISNULL((SELECT SUM(sf.Amount) FROM StudentFees sf JOIN AcademicYears fy ON fy.YearId = sf.AcademicYearId
                           WHERE sf.StudentId = s.StudentId AND sf.IsActive = 1
                             AND TRY_CAST(LEFT(LTRIM(fy.YearName), 4) AS INT) < TRY_CAST(LEFT(LTRIM(sy.YearName), 4) AS INT)), 0) AS PreviousFees,
                   ISNULL((SELECT SUM(fp.Amount) FROM FeePayments fp WHERE fp.StudentId = s.StudentId AND fp.IsDeleted = 0), 0) AS Collected,
                   ISNULL((SELECT SUM(fp.Discount) FROM FeePayments fp WHERE fp.StudentId = s.StudentId AND fp.IsDeleted = 0), 0) + ISNULL(s.AgreedDiscount, 0) AS Discount
            FROM Students s
            LEFT JOIN AcademicYears sy ON sy.YearId = s.AcademicYearId
            LEFT JOIN Classes  c   ON c.ClassId     = s.ClassId
            LEFT JOIN Sections sec ON sec.SectionId = s.SectionId
            LEFT JOIN Batches  b   ON b.BatchId     = s.BatchId
            WHERE s.Status = 'Active' AND s.AcademicYearId = @Yr
              AND (@ClassName IS NULL OR LTRIM(RTRIM(ISNULL(c.ClassName,''))) = @ClassName)
              AND (@SectionName IS NULL OR LTRIM(RTRIM(ISNULL(sec.SectionName,''))) = @SectionName)
              AND (@ClassName IS NULL OR @AnyBatch = 1 OR LTRIM(RTRIM(ISNULL(b.BatchName,''))) = @BatchName)
            ORDER BY s.FullName";

        var list = new List<FinanceStudentRow>();
        using var conn = db.Open();
        using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 60 };
        cmd.Parameters.AddWithValue("@ClassName", string.IsNullOrWhiteSpace(className) ? DBNull.Value : className.Trim());
        cmd.Parameters.AddWithValue("@BatchName", (batchName ?? "").Trim());
        cmd.Parameters.AddWithValue("@SectionName", string.IsNullOrWhiteSpace(sectionName) ? DBNull.Value : sectionName.Trim());
        cmd.Parameters.AddWithValue("@AnyBatch", anyBatch ? 1 : 0);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new FinanceStudentRow {
                StudentId = G.G<int>(r, "StudentId"), FullName = r.StudentName(db) ?? "",
                AdmissionNo = G.G<string>(r, "AdmissionNo") ?? "",
                ClassName = G.G<string>(r, "ClassName") ?? "", SectionName = G.G<string>(r, "SectionName") ?? "",
                BatchName = G.G<string>(r, "BatchName") ?? "",
                Phone = G.G<string>(r, "Phone") ?? "", FatherPhone = G.G<string>(r, "FatherPhone") ?? "",
                MotherPhone = G.G<string>(r, "MotherPhone") ?? "",
                TotalFees = G.G<decimal>(r, "TotalFees"), PreviousFees = G.G<decimal>(r, "PreviousFees"), Collected = G.G<decimal>(r, "Collected"),
                Discount = G.G<decimal>(r, "Discount"),
            });
        r.Close();

        // Additional charges typed on payments belong to the fee (same rule as the profile / Pay page and SQL/74's Finance
        // procedures). A student with no fee row stays "fee not set", so nothing is added for them.
        using var chCmd = new SqlCommand(@"SELECT fp.StudentId, fp.Remarks FROM FeePayments fp
            WHERE fp.IsDeleted = 0 AND fp.Remarks LIKE '%Additional Charges:%'", conn) { CommandTimeout = 60 };
        var charges = new Dictionary<int, decimal>();
        using (var cr = chCmd.ExecuteReader())
            while (cr.Read())
            {
                var id = G.G<int>(cr, "StudentId");
                charges[id] = charges.GetValueOrDefault(id) + AdditionalCharges.Parse(G.G<string>(cr, "Remarks"));
            }
        foreach (var row in list)
            if (row.TotalFees > 0 && charges.TryGetValue(row.StudentId, out var extra)) row.TotalFees += extra;
        return list;
    }

    static FinanceAcademicBreakdown MapAcademicData(SqlDataReader r) => new()
    {
        ClassName = G.G<string>(r, "ClassName") ?? "",
        BatchName = G.G<string>(r, "BatchName") ?? "",
        StudentCount = G.G<int>(r, "StudentCount"),
        TotalFees = G.G<decimal>(r, "TotalFees"),
        EstimatedCollected = G.G<decimal>(r, "EstimatedCollected"),
        EstimatedDiscount = G.G<decimal>(r, "EstimatedDiscount")
    };
}
