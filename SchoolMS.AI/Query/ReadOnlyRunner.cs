using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using SchoolMS.Domain;

namespace SchoolMS.AI.Query;

/// <summary>
/// The only place the assistant touches the database. Three independent protections keep it read-only:
/// the text must be a single SELECT, it runs inside a transaction that is always rolled back, and (recommended for a
/// live server) the connection string can use a SQL login that only has db_datareader.
/// </summary>
public sealed class ReadOnlyRunner(string connectionString, int timeoutSeconds)
{
    static readonly Regex Literals = new("'(?:[^']|'')*'", RegexOptions.Compiled);
    static readonly Regex Forbidden = new(
        @"\b(INSERT|UPDATE|DELETE|MERGE|DROP|ALTER|CREATE|TRUNCATE|EXEC|EXECUTE|GRANT|REVOKE|DENY|BACKUP|RESTORE|INTO|SHUTDOWN|DBCC|OPENROWSET|OPENQUERY|OPENDATASOURCE|BULK|WAITFOR)\b|;|--|/\*|\b(xp|sp)_\w+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static void EnsureReadOnly(string sql)
    {
        var bare = Literals.Replace(sql, "''").Trim();
        if (!bare.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) && !bare.StartsWith("WITH", StringComparison.OrdinalIgnoreCase))
            throw new QueryRejectedException("Sirf SELECT query chal sakti hai.");
        var bad = Forbidden.Match(bare);
        if (bad.Success) throw new QueryRejectedException($"Read-only guard ne query roki ('{bad.Value}').");
    }

    /// <summary>Runs the statements on one connection and returns each result as a list of column → value rows.</summary>
    public async Task<List<List<Dictionary<string, object?>>>> RunAsync(CancellationToken ct, params SqlText[] statements)
    {
        foreach (var s in statements) EnsureReadOnly(s.Text);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var results = new List<List<Dictionary<string, object?>>>();
            foreach (var statement in statements)
            {
                await using var command = new SqlCommand(statement.Text, connection, transaction) { CommandTimeout = timeoutSeconds };
                foreach (var (name, value) in statement.Parameters) command.Parameters.Add(Parameter(name, value));
                var rows = new List<Dictionary<string, object?>>();
                await using (var reader = await command.ExecuteReaderAsync(ct))
                {
                    while (await reader.ReadAsync(ct))
                    {
                        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                        for (int i = 0; i < reader.FieldCount; i++)
                            row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                        rows.Add(row);
                    }
                }
                results.Add(rows);
            }
            return results;
        }
        finally
        {
            try { await transaction.RollbackAsync(CancellationToken.None); } catch { /* connection already gone */ }
        }
    }

    static SqlParameter Parameter(string name, object value) => value switch
    {
        DateTime d => new SqlParameter(name, SqlDbType.Date) { Value = d },
        string s => new SqlParameter(name, SqlDbType.NVarChar, Math.Max(200, s.Length)) { Value = s },
        decimal m => new SqlParameter(name, SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = m },
        _ => new SqlParameter(name, value),
    };

    /// <summary>Replaces stored student names with the display form used on every screen of the site.</summary>
    public static void FormatStudentNames(List<Dictionary<string, object?>> rows)
    {
        foreach (var r in rows)
            if (r.TryGetValue("student", out var name) && name is string full && r.ContainsKey("father_name"))
                r["student"] = StudentNameFormatter.Format(full, r.GetValueOrDefault("father_name") as string, r.GetValueOrDefault("mother_name") as string);
    }
}
