using SchoolMS.Domain;
using SchoolMS.Repository;

namespace SchoolMS.Services;

/// <summary>The automatic fee reminder in the parent app: on a student's next due date, and on the 5th of every month to
/// everybody else who still owes fees (see <see cref="FeeReminderPlan"/>).</summary>
public class FeeReminderService(FeeReminderRepo repo, FeesService fees, ActivityNotifier notify)
{
    /// <summary>Sends what is due today and has not been sent yet. Returns how many parents were reminded.</summary>
    public int Run(DateTime today, int dueDay)
    {
        repo.EnsureSchema();
        var balances = fees.GetFinanceStudents(null, null, null, true).Where(r => r.TotalFees > 0).Select(r => (r.StudentId, r.Balance));
        var plan = FeeReminderPlan.For(today, dueDay, balances, repo.GetNextDueDates(), repo.GetSent());
        int sent = 0;
        foreach (var item in plan)
        {
            // logged first: if two runs overlap, only one of them sends
            if (!repo.TryLog(item.StudentId, item.Key, item.Balance)) continue;
            notify.FeeAutoReminder(item, dueDay, today);
            sent++;
        }
        return sent;
    }
}
