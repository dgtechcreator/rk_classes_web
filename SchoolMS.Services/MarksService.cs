using SchoolMS.Domain;
using SchoolMS.Repository;

namespace SchoolMS.Services;

public class MarksService(MarksRepo repo, ActivityNotifier? notify = null)
{
    public List<StudentMarkRow> GetStudentsForEntry(int? cls, int? sec, int? bat, int? yearId = null)
        => repo.GetStudentsForEntry(cls, sec, bat, yearId);
    public List<StudentMarkRow> GetStudentsWithMarks(int? cls, int? sec, int? bat, int subjectId, string examName, DateTime? testDate, int? yearId)
        => repo.GetStudentsWithMarks(cls, sec, bat, subjectId, examName, testDate, yearId);
    public void SaveMarkDirect(int sid, int subjectId, string examName, int yr, int classId, DateTime? testDate, decimal? marks, int maxMarks, bool isAbsent, int by)
    {
        repo.SaveMarkDirect(sid, subjectId, examName, yr, classId, testDate, marks, maxMarks, isAbsent, by);
        notify?.MarksEntered(sid, subjectId, examName, testDate, marks, maxMarks, isAbsent);
    }
    public List<TestMark> GetTestResult(string examName, int yr, int? cls, int? sec, int? bat, int? sid, DateTime? testDate)
        => repo.GetTestResult(examName, yr, cls, sec, bat, sid, testDate);
    public List<TestMark> GetAllMarksForClass(int? cls, int? sec, int? bat, int? yearId)
        => repo.GetAllMarksForClass(cls, sec, bat, yearId);
    /// <summary>The complete test report of one class + medium: every paper and every student's result.</summary>
    public ClassTestReport GetClassReport(int yearId, int classId, int sectionId)
        => ClassTestReport.Build(repo.GetReportStudents(yearId, classId, sectionId),
                                 repo.GetAllMarksForClass(classId, sectionId == 0 ? null : sectionId, null, yearId));

    /// <summary>One entry per class + medium that has students: how many students, papers and the class average %.</summary>
    public List<(ReportStudent Group, int Students, int Papers, int Appeared, decimal Average)> GetClassReportList(int yearId)
    {
        var students = repo.GetReportStudents(yearId, null, null);
        var marks = repo.GetAllMarksForClass(null, null, null, yearId);
        return students.GroupBy(s => (s.ClassId, s.SectionId)).Select(g =>
        {
            var report = ClassTestReport.Build(g, marks);
            var sat = report.Students.Where(r => r.Rank != null).ToList();
            return (g.First(), g.Count(), report.Papers.Count, sat.Count,
                    sat.Count == 0 ? 0m : Math.Round(sat.Average(r => r.Percentage), 1));
        }).ToList();
    }

    public List<TestMark> GetStudentAllMarks(int studentId)
        => repo.GetStudentAllMarks(studentId);
    public List<TopStudent> GetStudentRankings(int? yearId, int? classId, int? sectionId)
        => repo.GetStudentRankings(yearId, classId, sectionId);
    /// <summary>[batchBasis] = the percentage is out of the papers of the student's batch (see <see cref="BatchRankings"/>);
    /// otherwise out of every paper of the class.</summary>
    public List<TopStudent> GetSubjectWiseRankings(int? yearId, int? classId, int? sectionId, bool batchBasis = false)
        => batchBasis ? BatchRankings.SubjectWise(repo.GetAllMarksForClass(classId, sectionId, null, yearId))
                      : repo.GetSubjectWiseRankings(yearId, classId, sectionId);
    public List<TopStudent> GetOverallRankings(int? yearId, int? classId, int? sectionId, bool batchBasis = false)
        => batchBasis ? BatchRankings.Overall(repo.GetAllMarksForClass(classId, sectionId, null, yearId))
                      : repo.GetOverallRankings(yearId, classId, sectionId);
    public List<Exam> GetExamList(int? yearId, int? classId)
        => repo.GetExamList(yearId, classId);
    public List<TestMark> GetAllTestsByYear(int yearId)
        => repo.GetAllTestsByYear(yearId);
    public List<dynamic> GetTop5StudentsInSubject(string subjectName, int? classId, int? sectionId)
        => repo.GetTop5StudentsInSubject(subjectName, classId, sectionId);
}
