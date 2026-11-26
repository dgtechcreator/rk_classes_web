using SchoolMS.Domain;
using SchoolMS.Repository;

namespace SchoolMS.Services;

public class FeeStructureService(FeeStructureRepo repo)
{
    public List<FeeStructure>     GetAll(int? yr, int? cls, int? sec) => repo.GetAll(yr, cls, sec);
    public List<FeeStructure>     GetAllForStudent(int studentId)     => repo.GetAllForStudent(studentId);
    public int                    Save(FeeStructure fs, int by)       => repo.Save(fs, by);
    public void                   Delete(int id)                      => repo.Delete(id);
    public List<FeeStructureSummary> GetSummary(int? yr)             => repo.GetSummary(yr);
    public void                   ApplyToStudent(int sid)             => repo.ApplyToStudent(sid);
    public List<StudentFee>       GetStudentFees(int sid)             => repo.GetStudentFees(sid);
    /// <summary>Every Fees Due entry matching the filters: unpaid first, then part paid, then paid.</summary>
    public List<StudentFee> GetFeesLedger(int? yr, int? cls, int? sec, int? ft, string? status)
    {
        static int Rank(string s) => s switch { "Pending" => 0, "Partial" => 1, "Paid" => 2, _ => 3 };
        return repo.GetLedger(cls, sec)
            .Where(f => (yr == null || f.AcademicYearId == yr) && (ft == null || f.FeeTypeId == ft)
                        && (string.IsNullOrWhiteSpace(status) || string.Equals(f.Status, status, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => Rank(f.Status)).ThenBy(f => f.StudentName, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.StudentFeeId)
            .ToList();
    }
    public (List<StudentFee> data, int total) GetFeesDue(int? yr, int? cls, int? sec, int? ft, string? status, int pg, int ps)
    {
        var all = GetFeesLedger(yr, cls, sec, ft, status);
        return (all.Skip(Math.Max(0, pg - 1) * ps).Take(ps).ToList(), all.Count);
    }
    public int CollectFee(int sfId, decimal paid, decimal disc, decimal fine, string mode, string? tx, string? rem, int by)
        => repo.CollectFee(sfId, paid, disc, fine, mode, tx, rem, by);
    public int GenerateMonthlyFees(string month, int yearId) => repo.GenerateMonthlyFees(month, yearId);
}
