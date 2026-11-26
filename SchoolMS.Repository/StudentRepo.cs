using SchoolMS.DB;
using SchoolMS.Domain;
using Microsoft.Data.SqlClient;
using System.Data;
using G = SchoolMS.DB.CommonConnectivity;

namespace SchoolMS.Repository;

public class StudentRepo(CommonConnectivity db)
{
    public (List<Student> data, int total) GetAll(int pg, int ps, string? search, int? cls, int? sec, int? bat, int? yr, string? status)
    {
        // No year given -> the Current academic year, so every list/picker follows the Current year set in Masters.
        // Deleted (Inactive) students stay visible across years so they can always be restored.
        // A list without a status means the active students (a "Deleted" student must never leak into a list).
        status ??= "Active";
        if (yr == null && status != "Inactive" && status != "Deleted")
            yr = db.Sql($"SELECT {CurrentYear.Id} AS YearId", r => (int?)G.G<int?>(r, "YearId")).FirstOrDefault();
        var op = new SqlParameter("@TotalCount", SqlDbType.Int) { Direction = ParameterDirection.Output };
        // The stored procedure only looks at name / admission no / father's name. A search is done here instead, so a
        // parent can be found by father, mother, any word of the name or a phone number (see MatchesSearch).
        var tokens = SearchTokens(search);
        if (tokens.Length > 0)
        {
            var everyone = db.ReadPaged("sp_GetStudents", new() {
                { "@PageNo",1 }, { "@PageSize",1000000 }, { "@Search",null }, { "@ClassId",cls },
                { "@SectionId",sec }, { "@BatchId",bat }, { "@AcademicYearId",yr }, { "@Status",status }
            }, MapStudent, op);
            var hits = everyone.Where(s => MatchesSearch(s, tokens)).ToList();
            var skip = Math.Max(0, (pg - 1) * ps);
            return (hits.Skip(skip).Take(ps).ToList(), hits.Count);
        }
        var data = db.ReadPaged("sp_GetStudents", new() {
            { "@PageNo",pg }, { "@PageSize",ps }, { "@Search",null }, { "@ClassId",cls },
            { "@SectionId",sec }, { "@BatchId",bat }, { "@AcademicYearId",yr }, { "@Status",status }
        }, MapStudent, op);
        return (data, op.Value is DBNull ? 0 : Convert.ToInt32(op.Value));
    }

    static string[] SearchTokens(string? search)
        => (search ?? "").Split(new[] { ' ', ',', '.', '-' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length > 0).ToArray();

    /// <summary>Every typed word must appear somewhere in: the student's name (as stored and as displayed), father, mother, admission no, roll no or a phone number.</summary>
    public static bool MatchesSearch(Student s, string[] tokens)
    {
        var hay = string.Join(' ', new[] { s.FullName, s.DisplayName, s.FatherName, s.MotherName, s.AdmissionNo, s.RollNo, s.Phone, s.FatherPhone, s.MotherPhone }
            .Where(x => !string.IsNullOrWhiteSpace(x))).ToLowerInvariant();
        return tokens.All(hay.Contains);
    }
    public Student? GetById(int id)
    {
        var l = db.Read("sp_GetStudentById", new() { { "@StudentId", id } }, MapStudent);
        return l.FirstOrDefault();
    }

    public List<Student> GetByClassAndBatch(string className, string batchName)
    {
        var l = db.Read("sp_GetStudentsByClassAndBatch", new() {
            { "@ClassName", className },
            { "@BatchName", batchName }
        }, MapStudent);
        return l;
    }
    /// <summary>Moves the given ACTIVE students to one batch (e.g. a combined class split into Maths / S P). Returns how many moved.
    /// A student who actually changes batch gets the next free roll number of the new batch, so rolls never repeat there.</summary>
    public int SetBatch(IEnumerable<int> ids, int batchId)
    {
        var list = ids.Distinct().Take(1000).ToList();
        if (list.Count == 0) return 0;
        var names = string.Join(",", list.Select((_, i) => "@I" + i));
        var p = new Dictionary<string, object?> { { "@B", batchId } };
        for (int i = 0; i < list.Count; i++) p["@I" + i] = list[i];
        return db.ExecSql($@"
            ;WITH moved AS (
                SELECT s.StudentId,
                       ISNULL((SELECT MAX(TRY_CAST(LTRIM(RTRIM(x.RollNo)) AS INT)) FROM Students x
                               WHERE x.ClassId = s.ClassId AND x.SectionId = s.SectionId AND x.BatchId = @B AND x.Status = 'Active'
                                 AND ISNULL(x.AcademicYearId, 0) = ISNULL(s.AcademicYearId, 0)), 0)
                       + ROW_NUMBER() OVER (PARTITION BY s.AcademicYearId, s.ClassId, s.SectionId ORDER BY TRY_CAST(s.RollNo AS INT), s.FullName) AS NewRoll
                FROM Students s
                WHERE s.Status = 'Active' AND ISNULL(s.BatchId, 0) <> @B AND s.ClassId IS NOT NULL AND s.SectionId IS NOT NULL
                  AND s.StudentId IN ({names})
            )
            UPDATE s SET s.BatchId = @B, s.RollNo = ISNULL(CAST(m.NewRoll AS NVARCHAR(20)), s.RollNo)
            FROM Students s LEFT JOIN moved m ON m.StudentId = s.StudentId
            WHERE s.Status = 'Active' AND s.StudentId IN ({names})", p);
    }

    /// <summary>Sets (or clears, with null) the photo. sp_SaveStudent uses ISNULL(@pic, old), so it can never clear one.</summary>
    public void SetPhoto(int id, string? path)
        => db.ExecSql("UPDATE Students SET ProfilePicPath=@P WHERE StudentId=@Id", new() { { "@Id", id }, { "@P", path } });

    /// <summary>A student / parent fixing the student's own basic details: only the date of birth and the e-mail change
    /// (sp_SaveStudent would rewrite the whole record). Email null clears it.</summary>
    public void SetBasicDetails(int id, DateTime dateOfBirth, string? email)
        => db.ExecSql("UPDATE Students SET DateOfBirth=@Dob, Email=@Email WHERE StudentId=@Id",
            new() { { "@Id", id }, { "@Dob", dateOfBirth.Date }, { "@Email", string.IsNullOrWhiteSpace(email) ? null : email.Trim() } });

    /// <summary>Saves the discount agreed at admission (0 clears it). The SP rejects a negative amount or a missing reason.</summary>
    public void SetAgreedDiscount(int id, decimal amount, string? reason, int by)
        => db.Exec("sp_SetStudentAgreedDiscount", new() { { "@StudentId", id }, { "@Amount", amount }, { "@Reason", reason }, { "@By", by } });

    /// <summary>[by] = the logged-in user, remembered as "deleted by" (0 = unknown).</summary>
    public void Delete(int id, int by = 0)
    {
        db.Exec("sp_DeleteStudent", new() { { "@StudentId", id } });
        ActionAudit.StampDeleted(db, "student", id, by);
        StudentNameDirectory.Invalidate();
    }
    /// <summary>Second step of the life cycle: Inactive -> Deleted. A deleted student is shown only on Deleted Records.</summary>
    public void MarkDeleted(int id, int by = 0)
    {
        db.ExecSql("UPDATE Students SET Status='Deleted' WHERE StudentId=@Id", new() { { "@Id", id } });
        ActionAudit.StampDeleted(db, "student", id, by);
        StudentNameDirectory.Invalidate();
    }
    /// <summary>Deleted -> Inactive (one step back; the "deleted by" stamp stays).</summary>
    public void SetInactive(int id)
    {
        db.ExecSql("UPDATE Students SET Status='Inactive' WHERE StudentId=@Id", new() { { "@Id", id } });
        StudentNameDirectory.Invalidate();
    }
    public void Restore(int id)
    {
        db.Exec("sp_RestoreStudent", new() { { "@StudentId", id } });
        ActionAudit.ClearDeleted(db, "student", id);
        StudentNameDirectory.Invalidate();
    }
    /// <summary>StudentId -> (when, who) of every deleted student whose deletion was recorded.</summary>
    public Dictionary<int, (DateTime? at, string? by)> GetDeletedInfo() => ActionAudit.DeletedInfo(db, "student");

    // One roll list = the OTHER active students of the same academic year + Class + Medium (section) + Batch.
    const string SameRollList = @"ClassId = @c AND SectionId = @s AND ISNULL(BatchId, 0) = @b AND ISNULL(AcademicYearId, 0) = @y
              AND Status = 'Active' AND StudentId <> @id";

    SqlCommand RollListCommand(SqlConnection c, string sql, Student s)
    {
        var cmd = new SqlCommand(sql, c);
        cmd.Parameters.AddWithValue("@c", s.ClassId ?? 0);
        cmd.Parameters.AddWithValue("@s", s.SectionId ?? 0);
        cmd.Parameters.AddWithValue("@b", s.BatchId ?? 0);
        cmd.Parameters.AddWithValue("@y", s.AcademicYearId ?? 0);
        cmd.Parameters.AddWithValue("@id", s.StudentId);
        return cmd;
    }

    /// <summary>True when another student of the same roll list already has this roll number.</summary>
    public bool RollNoTaken(Student s, string roll)
    {
        using var c = db.Open();
        using var cmd = RollListCommand(c, $"SELECT COUNT(*) FROM Students WHERE {SameRollList} AND LTRIM(RTRIM(RollNo)) = @r", s);
        cmd.Parameters.AddWithValue("@r", roll);
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }

    /// <summary>Next free roll number of the student's roll list: highest existing numeric roll + 1 (never repeats one in use).</summary>
    public int NextRollNo(Student s)
    {
        using var c = db.Open();
        using var cmd = RollListCommand(c, $"SELECT ISNULL(MAX(TRY_CAST(LTRIM(RTRIM(RollNo)) AS INT)), 0) + 1 FROM Students WHERE {SameRollList}", s);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public int Save(Student s, string? pic, int by)
    {
        var id = SaveRaw(s, pic, by);
        StudentNameDirectory.Invalidate();
        if (id > 0) AddToMatchingAttendanceBatch(id);
        return id;
    }

    /// <summary>
    /// Attendance batches are fixed student lists, so a new admission would never show on the batch card. If the student's
    /// "Class Section Batch" (e.g. "8th English Morning") equals the name of an active attendance batch, add them to it.
    /// Never removes anyone, and a failure here must not fail the student save.
    /// </summary>
    void AddToMatchingAttendanceBatch(int studentId)
    {
        try
        {
            using var c = db.Open();
            using var cmd = new SqlCommand(@"
                INSERT INTO AttendanceBatchStudents (BatchId, StudentId)
                SELECT ab.BatchId, s.StudentId
                FROM Students s
                JOIN Classes  c   ON c.ClassId     = s.ClassId
                JOIN Sections sec ON sec.SectionId = s.SectionId
                JOIN Batches  b   ON b.BatchId     = s.BatchId
                JOIN AttendanceBatches ab ON ab.IsActive = 1
                     AND LTRIM(RTRIM(ab.BatchName)) = LTRIM(RTRIM(c.ClassName)) + ' ' + LTRIM(RTRIM(sec.SectionName)) + ' ' + LTRIM(RTRIM(b.BatchName))
                WHERE s.StudentId = @id AND s.Status = 'Active'
                  AND NOT EXISTS (SELECT 1 FROM AttendanceBatchStudents x WHERE x.BatchId = ab.BatchId AND x.StudentId = s.StudentId)", c);
            cmd.Parameters.AddWithValue("@id", studentId);
            cmd.ExecuteNonQuery();
        }
        catch { /* batch membership can still be fixed in Masters > Attendance Batches */ }
    }

    int SaveRaw(Student s, string? pic, int by) => db.ExecOut("sp_SaveStudent", new() {
        { "@StudentId",s.StudentId }, { "@AdmissionNo",s.AdmissionNo==""?null:s.AdmissionNo },
        { "@FullName",StudentNameFormatter.ToTitle(s.FullName) }, { "@DateOfBirth",s.DateOfBirth }, { "@Gender",s.Gender },
        { "@FatherName",(s.FatherName is null ? null : StudentNameFormatter.ToTitle(s.FatherName)) }, { "@MotherName",(s.MotherName is null ? null : StudentNameFormatter.ToTitle(s.MotherName)) }, { "@Phone",s.Phone },
        { "@FatherPhone",s.FatherPhone }, { "@MotherPhone",s.MotherPhone },
        { "@Email",s.Email }, { "@Address",s.Address }, { "@ProfilePicPath",pic },
        { "@AcademicYearId",s.AcademicYearId }, { "@ClassId",s.ClassId }, { "@SectionId",s.SectionId },
        { "@BatchId",s.BatchId }, { "@RollNo",s.RollNo }, { "@BloodGroup",s.BloodGroup },
        { "@Status",s.Status }, { "@AdmissionDate",s.AdmissionDate },
        { "@CreatedBy",by }
    }, "@NewStudentId");

    static Student MapStudent(SqlDataReader r) => new() {
        StudentId=G.G<int>(r,"StudentId"), AdmissionNo=G.G<string>(r,"AdmissionNo")??"",
        FullName=G.G<string>(r,"FullName")??"", DateOfBirth=G.G<DateTime?>(r,"DateOfBirth"),
        Gender=G.G<string>(r,"Gender"), FatherName=G.G<string>(r,"FatherName"),
        MotherName=G.G<string>(r,"MotherName"), Phone=G.G<string>(r,"Phone"),
        FatherPhone=G.G<string>(r,"FatherPhone"), MotherPhone=G.G<string>(r,"MotherPhone"),
        Email=G.G<string>(r,"Email"), Address=G.G<string>(r,"Address"),
        ProfilePicPath=G.G<string>(r,"ProfilePicPath"),
        AcademicYearId=G.G<int?>(r,"AcademicYearId"), YearName=G.G<string>(r,"YearName"),
        ClassId=G.G<int?>(r,"ClassId"), ClassName=G.G<string>(r,"ClassName"),
        SectionId=G.G<int?>(r,"SectionId"), SectionName=G.G<string>(r,"SectionName"),
        BatchId=G.G<int?>(r,"BatchId"), BatchName=G.G<string>(r,"BatchName"),
        RollNo=G.G<string>(r,"RollNo"), BloodGroup=G.G<string>(r,"BloodGroup"),
        Status=G.G<string>(r,"Status")??"Active", CreatedAt=G.G<DateTime>(r,"CreatedAt"),
        AdmissionDate=G.G<DateTime?>(r,"AdmissionDate"),
        Nationality=G.G<string>(r,"Nationality"), MotherTongue=G.G<string>(r,"MotherTongue"),
        Religion=G.G<string>(r,"Religion"), PlaceOfBirth=G.G<string>(r,"PlaceOfBirth"),
        AadhaarNo=G.G<string>(r,"AadhaarNo"), AlternatePhone=G.G<string>(r,"AlternatePhone"),
        PreviousPercentage=G.G<string>(r,"PreviousPercentage"), PreviousSchool=G.G<string>(r,"PreviousSchool"),
        Board=G.G<string>(r,"Board"), FatherOccupation=G.G<string>(r,"FatherOccupation"),
        MotherOccupation=G.G<string>(r,"MotherOccupation"), GuardianName=G.G<string>(r,"GuardianName"),
        GuardianOccupation=G.G<string>(r,"GuardianOccupation"), GuardianPhone=G.G<string>(r,"GuardianPhone"),
        City=G.G<string>(r,"City"), State=G.G<string>(r,"State"), District=G.G<string>(r,"District"),
        Pincode=G.G<string>(r,"Pincode"), PermanentAddress=G.G<string>(r,"PermanentAddress"),
        AgreedDiscount=G.G<decimal>(r,"AgreedDiscount"), AgreedDiscountReason=G.G<string>(r,"AgreedDiscountReason"),
        CreatedBy=G.G<int?>(r,"CreatedBy"), CreatedByName=G.G<string>(r,"CreatedByName"),
        DeletedBy=G.G<int?>(r,"DeletedBy"), DeletedByName=G.G<string>(r,"DeletedByName")
    };
}
