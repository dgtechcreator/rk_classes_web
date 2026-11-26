namespace SchoolMS.Domain;

/// <summary>One automatic fee reminder to send. [Key] makes sure it goes only once.</summary>
public record FeeReminderItem(int StudentId, decimal Balance, string Key, DateTime? DueDate)
{
    /// <summary>True = the student's own "next due date" has come; false = the monthly reminder.</summary>
    public bool IsDueDate => DueDate != null;
}

/// <summary>
/// Who gets an automatic fee reminder today:
///  1. on the "next due date" written on the student's latest receipt;
///  2. every month on the due day (the 5th) everybody else who still owes fees - not those whose own due date is still
///     to come, and not those just reminded for a due date.
/// When the website was not running on the day itself, it is still sent up to [CatchUpDays] days later.
/// </summary>
public static class FeeReminderPlan
{
    public const int CatchUpDays = 2;

    /// <param name="balances">Students who owe fees (balance of 1 rupee or more).</param>
    /// <param name="nextDue">Next due date on each student's latest receipt, where one was written.</param>
    /// <param name="sentKeys">(student, key) pairs already sent.</param>
    public static List<FeeReminderItem> For(DateTime today, int dueDay, IEnumerable<(int StudentId, decimal Balance)> balances,
        IReadOnlyDictionary<int, DateTime> nextDue, IReadOnlySet<(int, string)> sentKeys)
    {
        today = today.Date;
        dueDay = Math.Clamp(dueDay, 1, 28);
        var monthDay = new DateTime(today.Year, today.Month, dueDay);
        var monthly = today >= monthDay && today <= monthDay.AddDays(CatchUpDays);
        var monthKey = $"feeauto:month:{today:yyyyMM}";

        var list = new List<FeeReminderItem>();
        foreach (var (id, balance) in balances.Where(b => b.Balance >= 1))
        {
            DateTime? due = nextDue.TryGetValue(id, out var d) ? d.Date : null;
            if (due != null && due <= today && due >= today.AddDays(-CatchUpDays))
            {
                var key = $"feeauto:due:{due:yyyyMMdd}";
                // a due date that falls on / around the 5th replaces that month's monthly reminder
                if (!sentKeys.Contains((id, key)) && !sentKeys.Contains((id, monthKey))) list.Add(new(id, balance, key, due));
                continue;
            }
            if (!monthly) continue;
            if (due != null && due > today) continue;                                   // will hear on their own date
            if (due != null && due >= monthDay.AddDays(-CatchUpDays)) continue;          // just reminded for that date
            if (!sentKeys.Contains((id, monthKey))) list.Add(new(id, balance, monthKey, null));
        }
        return list;
    }
}
