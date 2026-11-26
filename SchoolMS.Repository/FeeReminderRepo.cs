using SchoolMS.DB;
using G = SchoolMS.DB.CommonConnectivity;

namespace SchoolMS.Repository;

/// <summary>The log of automatic fee reminders (so each goes only once, also after a restart) and the next due dates.
/// The table is created on first use (same as SQL/84).</summary>
public class FeeReminderRepo(CommonConnectivity db)
{
    const string Schema = @"
IF OBJECT_ID('dbo.FeeReminderLog', 'U') IS NULL
    CREATE TABLE dbo.FeeReminderLog (
        StudentId   INT           NOT NULL,
        ReminderKey NVARCHAR(60)  NOT NULL,
        Balance     DECIMAL(12,2) NOT NULL,
        SentAt      DATETIME      NOT NULL CONSTRAINT DF_FeeReminderLog_SentAt DEFAULT GETDATE(),
        CONSTRAINT PK_FeeReminderLog PRIMARY KEY (StudentId, ReminderKey)
    );";

    public void EnsureSchema() => db.ExecSql(Schema, new());

    /// <summary>(student, key) of everything sent in the last two months.</summary>
    public HashSet<(int, string)> GetSent()
        => db.Sql("SELECT StudentId, ReminderKey FROM FeeReminderLog WHERE SentAt >= DATEADD(day, -62, GETDATE())",
                  r => (G.G<int>(r, "StudentId"), G.G<string>(r, "ReminderKey") ?? "")).ToHashSet();

    /// <summary>Records the reminder; false when it was already recorded (another run sent it).</summary>
    public bool TryLog(int studentId, string key, decimal balance)
        => db.ExecSql(@"
            INSERT INTO FeeReminderLog (StudentId, ReminderKey, Balance)
            SELECT @S, @K, @B WHERE NOT EXISTS (SELECT 1 FROM FeeReminderLog WITH (UPDLOCK, HOLDLOCK) WHERE StudentId = @S AND ReminderKey = @K)",
            new() { { "@S", studentId }, { "@K", key }, { "@B", balance } }) > 0;

    /// <summary>The "next due date" on each student's latest receipt (students whose latest receipt has none are absent).</summary>
    public Dictionary<int, DateTime> GetNextDueDates()
        => db.Sql(@"
            SELECT StudentId, DueDate FROM (
                SELECT StudentId, DueDate, ROW_NUMBER() OVER (PARTITION BY StudentId ORDER BY PaymentDate DESC, PaymentId DESC) AS rn
                FROM FeePayments WHERE IsDeleted = 0) x
            WHERE rn = 1 AND DueDate IS NOT NULL",
            r => (Id: G.G<int>(r, "StudentId"), Due: G.G<DateTime>(r, "DueDate"))).ToDictionary(x => x.Id, x => x.Due);
}
