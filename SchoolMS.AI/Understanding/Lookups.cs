using SchoolMS.AI.Query;
using SchoolMS.Domain;

namespace SchoolMS.AI.Understanding;

public sealed record Person(int Id, string Name, string Display, bool Active = true);

/// <summary>The names that exist in the database (classes, batches, students ...), used to recognise them in a question.</summary>
public sealed class Lookups
{
    public List<string> Classes { get; init; } = new();
    public List<string> Mediums { get; init; } = new();
    public List<string> Batches { get; init; } = new();
    public List<string> Subjects { get; init; } = new();
    public List<string> Exams { get; init; } = new();
    public List<string> PaymentModes { get; init; } = new();
    public List<string> FeeTypes { get; init; } = new();
    public List<string> ExpenseCategories { get; init; } = new();
    public List<string> Years { get; init; } = new();
    public List<Person> Students { get; init; } = new();
    public List<Person> Faculty { get; init; } = new();
    /// <summary>Staff logins (who collected / marked / entered something).</summary>
    public List<string> Users { get; init; } = new();
}

public sealed class LookupDirectory(ReadOnlyRunner runner)
{
    static readonly TimeSpan Ttl = TimeSpan.FromMinutes(2);
    readonly SemaphoreSlim _gate = new(1, 1);
    Lookups? _cached;
    DateTime _loadedAt;

    public async Task<Lookups> GetAsync(CancellationToken ct)
    {
        if (_cached != null && DateTime.UtcNow - _loadedAt < Ttl) return _cached;
        await _gate.WaitAsync(ct);
        try
        {
            if (_cached != null && DateTime.UtcNow - _loadedAt < Ttl) return _cached;
            // the first query proves the database is reachable; after that a missing table only empties one list
            var classes = await Query("SELECT DISTINCT LTRIM(RTRIM(ClassName)) AS v FROM Classes", ct);
            _cached = new Lookups
            {
                Classes = Texts(classes),
                Mediums = await List("SELECT DISTINCT LTRIM(RTRIM(SectionName)) AS v FROM Sections", ct),
                Batches = await List("SELECT DISTINCT LTRIM(RTRIM(BatchName)) AS v FROM Batches", ct),
                Subjects = await List("SELECT DISTINCT LTRIM(RTRIM(SubjectName)) AS v FROM Subjects", ct),
                Exams = await List("SELECT DISTINCT LTRIM(RTRIM(ExamName)) AS v FROM Exams", ct),
                PaymentModes = (await List("SELECT LTRIM(RTRIM(ModeName)) AS v FROM PaymentModes", ct))
                    .Concat(await List("SELECT DISTINCT LTRIM(RTRIM(PaymentMode)) AS v FROM FeePayments", ct))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                FeeTypes = await List("SELECT DISTINCT LTRIM(RTRIM(TypeName)) AS v FROM FeeTypes", ct),
                ExpenseCategories = (await List("SELECT DISTINCT LTRIM(RTRIM(CategoryName)) AS v FROM ExpenseCategories", ct))
                    .Append("Teacher Salary").Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Years = await List("SELECT LTRIM(RTRIM(YearName)) AS v FROM AcademicYears", ct),
                Users = await List("SELECT DISTINCT LTRIM(RTRIM(FullName)) AS v FROM Users WHERE IsActive = 1", ct),
                Students = await People("SELECT StudentId AS id, FullName, FatherName, MotherName, Status FROM Students", ct, true),
                Faculty = await People("SELECT FacultyId AS id, FullName, NULL AS FatherName, NULL AS MotherName, Status FROM Faculty WHERE DeletedAt IS NULL", ct, false),
            };
            _loadedAt = DateTime.UtcNow;
            return _cached;
        }
        finally { _gate.Release(); }
    }

    async Task<List<Dictionary<string, object?>>> Query(string sql, CancellationToken ct)
        => (await runner.RunAsync(ct, new SqlText(sql, new())))[0];

    static List<string> Texts(List<Dictionary<string, object?>> rows)
        => rows.Select(r => r["v"] as string).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).ToList();

    async Task<List<string>> List(string sql, CancellationToken ct)
    {
        try { return Texts(await Query(sql, ct)); }
        catch (Microsoft.Data.SqlClient.SqlException) { return new(); }
    }

    async Task<List<Person>> People(string sql, CancellationToken ct, bool student)
    {
        try
        {
            return (await Query(sql, ct)).Select(r =>
            {
                var name = (r["FullName"] as string ?? "").Trim();
                var display = student ? StudentNameFormatter.Format(name, r["FatherName"] as string, r["MotherName"] as string) : name;
                return new Person(Convert.ToInt32(r["id"]), name, display, string.Equals(r["Status"] as string ?? "Active", "Active", StringComparison.OrdinalIgnoreCase));
            }).Where(p => p.Name.Length > 0).ToList();
        }
        catch (Microsoft.Data.SqlClient.SqlException) { return new(); }
    }
}
