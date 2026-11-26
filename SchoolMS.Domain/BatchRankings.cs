namespace SchoolMS.Domain;

/// <summary>Top Students on the "batch tests" basis: the percentage is out of the papers of the student's own batch
/// (the same figure as the class-wise test report). The other basis, "class total", counts every paper of the class
/// (MarksRepo.GetOverallRankings / GetSubjectWiseRankings). A missed paper counts 0 in both.</summary>
public static class BatchRankings
{
    /// <summary>One row per student who has marks: all tests and subjects together.</summary>
    public static List<TopStudent> Overall(IEnumerable<TestMark> marks) => PerClass(marks).ToList();

    /// <summary>One row per student and subject.</summary>
    public static List<TopStudent> SubjectWise(IEnumerable<TestMark> marks)
        // by name, not id: a subject entered twice under one name counts as one subject (as on the class-total basis)
        => marks.GroupBy(m => (m.SubjectName ?? "").Trim().ToUpperInvariant()).SelectMany(subject => PerClass(subject).Select(row =>
        {
            row.SubjectName = subject.First().SubjectName;
            row.SubjectCode = subject.First().SubjectCode;
            return row;
        })).ToList();

    static IEnumerable<TopStudent> PerClass(IEnumerable<TestMark> marks)
        => marks.GroupBy(m => (m.ClassId, m.SectionId)).SelectMany(group =>
        {
            var first = group.GroupBy(m => m.StudentId).ToDictionary(g => g.Key, g => g.First());
            var students = first.Values.Select(m => new ReportStudent {
                StudentId = m.StudentId, FullName = m.FullName, BatchName = (m.BatchName ?? "").Trim() });
            return ClassTestReport.Build(students, group).Students.Where(r => r.Given > 0).Select(r =>
            {
                var m = first[r.Student.StudentId];
                return new TopStudent {
                    StudentId = m.StudentId, FullName = m.FullName, AdmissionNo = m.AdmissionNo, RollNo = m.RollNo,
                    ClassName = m.ClassName, SectionName = m.SectionName, BatchName = m.BatchName, YearName = m.YearName,
                    TotalObtained = r.Obtained, TotalMax = r.OutOf, Percentage = r.Percentage,
                };
            });
        });
}
