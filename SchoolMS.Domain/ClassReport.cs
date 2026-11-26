namespace SchoolMS.Domain;

/// <summary>An active student as listed in a class report.</summary>
public class ReportStudent
{
    public int    StudentId   { get; set; }
    public string FullName    { get; set; } = "";
    public string AdmissionNo { get; set; } = "";
    public string RollNo      { get; set; } = "";
    public int    ClassId     { get; set; }
    public string ClassName   { get; set; } = "";
    public int    SectionId   { get; set; }
    public string SectionName { get; set; } = "";
    public string BatchName   { get; set; } = "";
}

/// <summary>One paper (a test of one subject) of a class, with how the class did in it.</summary>
public class ReportPaper
{
    public int       ExamId      { get; set; }
    public int       SubjectId   { get; set; }
    public string    ExamName    { get; set; } = "";
    public string    SubjectName { get; set; } = "";
    public DateTime? TestDate    { get; set; }
    public int       MaxMarks    { get; set; }
    public int       Appeared    { get; set; }
    public int       Absent      { get; set; }
    public decimal   Average     { get; set; }
    public decimal   Highest     { get; set; }
    public string    Topper      { get; set; } = "";
    public string    Key => $"{ExamId}:{SubjectId}";
}

/// <summary>One student's result over all papers of the class.</summary>
public class ReportRow
{
    public ReportStudent Student { get; set; } = new();
    /// <summary>Paper key -> marks; a null value = marked absent. A paper without a key has no entry for the student.</summary>
    public Dictionary<string, decimal?> Marks { get; set; } = new();
    /// <summary>The papers that count for this student: their batch's papers.</summary>
    public List<string> Counted { get; set; } = new();
    public decimal Obtained   { get; set; }
    public decimal OutOf      { get; set; }
    public decimal Percentage { get; set; }
    public int     Given      { get; set; }
    public int     Missed     { get; set; }
    /// <summary>Null when the student has not given any paper.</summary>
    public int?    Rank       { get; set; }
}

public class ClassTestReport
{
    public List<ReportPaper> Papers { get; set; } = new();
    public List<ReportRow>   Students { get; set; } = new();

    /// <summary>A batch has taken a paper when at least this share of the paper's entries are its students (one student
    /// who changed batch must not make the old batch's papers count for the whole new batch).</summary>
    const double BatchShare = 0.2;

    /// <summary>
    /// "Out of" is the total of every paper of the student's BATCH (Morning and Evening often write different papers), so a
    /// missed paper counts 0. Where the batches write the same paper this is the same as the whole class. Papers are
    /// listed newest first, students by rank and then those without any marks.
    /// </summary>
    public static ClassTestReport Build(IEnumerable<ReportStudent> students, IEnumerable<TestMark> marks)
    {
        var studentList = students.ToList();
        var ids = studentList.Select(s => s.StudentId).ToHashSet();
        var mine = marks.Where(m => ids.Contains(m.StudentId)).ToList();
        var names = studentList.ToDictionary(s => s.StudentId, s => s.FullName);

        var papers = mine.GroupBy(m => (m.ExamId, m.SubjectId)).Select(g =>
        {
            var sat = g.Where(m => m.MarksObtained.HasValue).OrderByDescending(m => m.MarksObtained).ToList();
            var first = g.First();
            return new ReportPaper {
                ExamId = first.ExamId, SubjectId = first.SubjectId, ExamName = (first.ExamName ?? "").Trim(),
                SubjectName = (first.SubjectName ?? "").Trim(), TestDate = first.TestDate, MaxMarks = g.Max(m => m.MaxMarks),
                Appeared = sat.Count, Absent = g.Count() - sat.Count,
                Average = sat.Count == 0 ? 0 : Math.Round(sat.Average(m => m.MarksObtained!.Value), 1),
                Highest = sat.Count == 0 ? 0 : sat[0].MarksObtained!.Value,
                Topper = sat.Count == 0 ? "" : string.Join(", ", sat.Where(m => m.MarksObtained == sat[0].MarksObtained).Select(m => names[m.StudentId])),
            };
        })
        .Where(p => p.Appeared > 0)     // a paper nobody has marks for does not count against anybody
        .OrderByDescending(p => p.TestDate).ThenBy(p => p.SubjectName).ThenBy(p => p.ExamName).ToList();

        var keys = papers.Select(p => p.Key).ToHashSet();
        var maxOf = papers.ToDictionary(p => p.Key, p => (decimal)p.MaxMarks);
        var byStudent = mine.GroupBy(m => m.StudentId).ToDictionary(g => g.Key, g => g.ToList());

        // which papers each batch has taken
        var batchOf = studentList.ToDictionary(s => s.StudentId, s => s.BatchName);
        var batchPapers = new Dictionary<string, HashSet<string>>();
        foreach (var paper in mine.GroupBy(m => $"{m.ExamId}:{m.SubjectId}").Where(g => keys.Contains(g.Key)))
        {
            var total = paper.Count();
            foreach (var batch in paper.GroupBy(m => batchOf[m.StudentId]).Where(g => g.Count() >= total * BatchShare))
            {
                if (!batchPapers.TryGetValue(batch.Key, out var set)) batchPapers[batch.Key] = set = new();
                set.Add(paper.Key);
            }
        }

        var rows = studentList.Select(s =>
        {
            var row = new ReportRow { Student = s };
            if (byStudent.TryGetValue(s.StudentId, out var list))
                foreach (var m in list)
                {
                    var key = $"{m.ExamId}:{m.SubjectId}";
                    if (keys.Contains(key)) row.Marks[key] = m.MarksObtained;
                }
            // the batch's papers, plus any other paper this student actually has an entry for
            var counted = batchPapers.TryGetValue(s.BatchName, out var own) ? own.Union(row.Marks.Keys).ToList() : row.Marks.Keys.ToList();
            row.Counted = counted;
            row.Given = row.Marks.Values.Count(v => v.HasValue);
            row.Missed = counted.Count - row.Given;
            row.Obtained = row.Marks.Values.Sum(v => v ?? 0);
            row.OutOf = counted.Sum(k => maxOf[k]);
            row.Percentage = row.OutOf > 0 ? Math.Round(row.Obtained * 100m / row.OutOf, 2) : 0;
            return row;
        })
        .OrderByDescending(r => r.Given > 0).ThenByDescending(r => r.Percentage).ThenBy(r => r.Student.FullName, StringComparer.OrdinalIgnoreCase)
        .ToList();

        // equal percentage = equal rank (1, 2, 2, 4 ...)
        for (int i = 0; i < rows.Count && rows[i].Given > 0; i++)
            rows[i].Rank = i > 0 && rows[i].Percentage == rows[i - 1].Percentage ? rows[i - 1].Rank : i + 1;

        return new ClassTestReport { Papers = papers, Students = rows };
    }
}
