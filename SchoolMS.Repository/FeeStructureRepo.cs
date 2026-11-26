using SchoolMS.DB;
using SchoolMS.Domain;
using Microsoft.Data.SqlClient;
using System.Data;
using G = SchoolMS.DB.CommonConnectivity;

namespace SchoolMS.Repository;

public class FeeStructureRepo(CommonConnectivity db)
{
    public List<FeeStructure> GetAll(int? yearId, int? classId, int? sectionId)
        => db.Read("sp_GetFeeStructure",
            new() { {"@AcademicYearId",yearId}, {"@ClassId",classId}, {"@SectionId",sectionId} },
            r => new FeeStructure {
                StructureId    = G.G<int>(r,"StructureId"),
                AcademicYearId = G.G<int>(r,"AcademicYearId"),
                YearName       = G.G<string>(r,"YearName"),
                ClassId        = G.G<int>(r,"ClassId"),
                ClassName      = G.G<string>(r,"ClassName"),
                SectionId      = G.G<int>(r,"SectionId"),
                SectionName    = G.G<string>(r,"SectionName"),
                FeeTypeId      = G.G<int>(r,"FeeTypeId"),
                FeeTypeName    = G.G<string>(r,"FeeTypeName"),
                Amount         = G.G<decimal>(r,"Amount"),
                DueDay         = G.G<int>(r,"DueDay"),
                IsMonthly      = G.G<bool>(r,"IsMonthly"),
                Remarks        = G.G<string>(r,"Remarks"),
                CreatedByName  = G.G<string>(r,"CreatedByName"),
                CreatedAt      = G.G<DateTime>(r,"CreatedAt")
            });

    public int Save(FeeStructure fs, int by)
        => db.ExecOut("sp_SaveFeeStructure", new() {
            {"@StructureId",fs.StructureId}, {"@AcademicYearId",fs.AcademicYearId},
            {"@ClassId",fs.ClassId}, {"@SectionId",fs.SectionId},
            {"@FeeTypeId",fs.FeeTypeId}, {"@Amount",fs.Amount},
            {"@DueDay",fs.DueDay}, {"@IsMonthly",fs.IsMonthly},
            {"@Remarks",fs.Remarks}, {"@CreatedBy",by}
        }, "@NewId");

    public void Delete(int structureId)
        => db.Exec("sp_DeleteFeeStructure", new() { {"@StructureId",structureId} });

    /// <summary>
    /// Smart lookup: tries 4 levels of matching (year+class+section → year+class →
    /// name-based class+section → name-based class-only) so fee always shows even
    /// when stored IDs differ between Students and FeeStructure.
    /// </summary>
    public List<FeeStructure> GetAllForStudent(int studentId)
        => db.Read("sp_GetFeeStructureByStudent",
            new() { {"@StudentId", studentId} },
            r => new FeeStructure {
                StructureId    = G.G<int>(r,"StructureId"),
                AcademicYearId = G.G<int>(r,"AcademicYearId"),
                YearName       = G.G<string>(r,"YearName"),
                ClassId        = G.G<int>(r,"ClassId"),
                ClassName      = G.G<string>(r,"ClassName"),
                SectionId      = G.G<int>(r,"SectionId"),
                SectionName    = G.G<string>(r,"SectionName"),
                FeeTypeId      = G.G<int>(r,"FeeTypeId"),
                FeeTypeName    = G.G<string>(r,"FeeTypeName"),
                Amount         = G.G<decimal>(r,"Amount"),
                DueDay         = G.G<int>(r,"DueDay"),
                IsMonthly      = G.G<bool>(r,"IsMonthly"),
                Remarks        = G.G<string>(r,"Remarks"),
                CreatedByName  = G.G<string>(r,"CreatedByName"),
                CreatedAt      = G.G<DateTime>(r,"CreatedAt")
            });

    public List<FeeStructureSummary> GetSummary(int? yearId)
        => db.Read("sp_GetFeeStructureSummary", new() { {"@AcademicYearId",yearId} },
            r => new FeeStructureSummary {
                ClassName       = G.G<string>(r,"ClassName"),
                SectionName     = G.G<string>(r,"SectionName"),
                YearName        = G.G<string>(r,"YearName"),
                StudentCount    = G.G<int>(r,"StudentCount"),
                TotalMonthlyFee = G.G<decimal>(r,"TotalMonthlyFee"),
                FeeHeads        = G.G<int>(r,"FeeHeads"),
                CollectedAmt    = G.G<decimal>(r,"CollectedAmt"),
                PendingAmt      = G.G<decimal>(r,"PendingAmt")
            });

    public void ApplyToStudent(int studentId)
        => db.Exec("sp_SyncStudentFees", new() { {"@StudentId",studentId} });

    public List<StudentFee> GetStudentFees(int studentId)
        => db.Read("sp_GetStudentFees", new() { {"@StudentId",studentId} }, MapStudentFee);

    /// <summary>The Fees Due ledger: every active fee entry (all years) of the active students of the class / medium, with
    /// Paid / Discount / Balance / Status worked out from the receipts (see <see cref="FeeLedger"/>). Year, fee type and
    /// status are filtered by the caller, after the money has been spread over all of a student's entries.</summary>
    public List<StudentFee> GetLedger(int? cls, int? sec)
    {
        const string who = @" s.Status = 'Active' AND (@C IS NULL OR s.ClassId = @C) AND (@S IS NULL OR s.SectionId = @S) ";
        Dictionary<string, object?> P() => new() { { "@C", cls }, { "@S", sec } };

        var entries = db.SqlP(@"
            SELECT sf.*, ft.TypeName AS FeeTypeName, ay.YearName, s.FullName AS StudentName, s.AdmissionNo, s.RollNo,
                   c.ClassName, sc.SectionName
            FROM StudentFees sf
            JOIN Students s ON s.StudentId = sf.StudentId
            LEFT JOIN FeeTypes ft      ON ft.FeeTypeId = sf.FeeTypeId
            LEFT JOIN AcademicYears ay ON ay.YearId    = sf.AcademicYearId
            LEFT JOIN Classes c        ON c.ClassId    = s.ClassId
            LEFT JOIN Sections sc      ON sc.SectionId = s.SectionId
            WHERE sf.IsActive = 1 AND" + who + @"
            ORDER BY sf.StudentId, TRY_CAST(LEFT(LTRIM(ay.YearName), 4) AS INT), sf.DueDate, sf.StudentFeeId", P(), MapStudentFee);

        var money = db.SqlP(@"
            SELECT s.StudentId,
                   ISNULL((SELECT SUM(fp.Amount)   FROM FeePayments fp WHERE fp.StudentId = s.StudentId AND fp.IsDeleted = 0), 0) AS Received,
                   ISNULL((SELECT SUM(fp.Discount) FROM FeePayments fp WHERE fp.StudentId = s.StudentId AND fp.IsDeleted = 0), 0)
                     + ISNULL(s.AgreedDiscount, 0) AS Discount
            FROM Students s WHERE" + who, P(),
            r => (Id: G.G<int>(r, "StudentId"), Received: G.G<decimal>(r, "Received"), Discount: G.G<decimal>(r, "Discount")))
            .ToDictionary(x => x.Id);

        // Additional charges typed on receipts are part of the fee (same rule as Finance and the Pay page).
        var charges = db.SqlP(@"
            SELECT fp.StudentId, fp.Remarks FROM FeePayments fp JOIN Students s ON s.StudentId = fp.StudentId
            WHERE fp.IsDeleted = 0 AND fp.Remarks LIKE '%Additional Charges:%' AND" + who, P(),
            r => (Id: G.G<int>(r, "StudentId"), Amount: AdditionalCharges.Parse(G.G<string>(r, "Remarks"))))
            .GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));

        foreach (var group in entries.GroupBy(e => e.StudentId))
        {
            money.TryGetValue(group.Key, out var m);
            FeeLedger.Apply(group.ToList(), m.Received, m.Discount, charges.GetValueOrDefault(group.Key));
        }
        return entries;
    }

    public int CollectFee(int studentFeeId, decimal paid, decimal disc, decimal fine,
                          string mode, string? txRef, string? remarks, int by)
        => db.ExecOut("sp_CollectStudentFee", new() {
            {"@StudentFeeId",studentFeeId}, {"@PaidAmount",paid},
            {"@Discount",disc}, {"@LateFine",fine},
            {"@PaymentMode",mode}, {"@TransactionRef",txRef},
            {"@Remarks",remarks}, {"@CollectedBy",by}
        }, "@NewPaymentId");

    public int GenerateMonthlyFees(string month, int yearId)
        => db.ExecOut("sp_GenerateMonthlyFees",
            new() { {"@Month",month}, {"@AcademicYearId",yearId} }, "@FeesGenerated");

    StudentFee MapStudentFee(SqlDataReader r) => new() {
        StudentFeeId   = G.G<int>(r,"StudentFeeId"),
        StudentId      = G.G<int>(r,"StudentId"),
        StudentName    = r.StudentName(db, "StudentName"),
        AdmissionNo    = G.G<string>(r,"AdmissionNo"),
        RollNo         = G.G<string>(r,"RollNo"),
        ClassName      = G.G<string>(r,"ClassName"),
        SectionName    = G.G<string>(r,"SectionName"),
        StructureId    = G.G<int>(r,"StructureId"),
        AcademicYearId = G.G<int>(r,"AcademicYearId"),
        YearName       = G.G<string>(r,"YearName"),
        FeeTypeId      = G.G<int>(r,"FeeTypeId"),
        FeeTypeName    = G.G<string>(r,"FeeTypeName"),
        Month          = G.G<string>(r,"Month"),
        DueDate        = G.G<DateTime?>(r,"DueDate"),
        Amount         = G.G<decimal>(r,"Amount"),
        PaidAmount     = G.G<decimal>(r,"PaidAmount"),
        Discount       = G.G<decimal>(r,"Discount"),
        LateFine       = G.G<decimal>(r,"LateFine"),
        BalanceAmount  = G.G<decimal>(r,"BalanceAmount"),
        Status         = G.G<string>(r,"Status") ?? "Pending",
        CreatedAt      = G.G<DateTime>(r,"CreatedAt")
    };
}
