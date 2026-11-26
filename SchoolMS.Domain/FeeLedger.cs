namespace SchoolMS.Domain;

/// <summary>Paid, discount and balance of each fee entry of the Fees Due ledger, worked out from the receipts with the same
/// rule as Finance: balance = fee + additional charges - discount - money received. The ledger used to show the
/// StudentFees.PaidAmount column, which receipts do not update, so it listed everybody as unpaid.</summary>
public static class FeeLedger
{
    /// <summary>
    /// [entries] = ALL active fee entries of ONE student, oldest first. The money received and the discount fill the
    /// oldest entry first (as Finance counts previous years' dues); the additional charges belong to the newest entry;
    /// anything received beyond the fees shows on the newest entry as a negative balance (advance).
    /// </summary>
    public static void Apply(IReadOnlyList<StudentFee> entries, decimal received, decimal discount, decimal charges)
    {
        foreach (var e in entries)
        {
            e.AdditionalFees = e.PaidAmount = e.Discount = e.LateFine = e.BalanceAmount = 0;
        }
        var open = entries.Where(e => e.Status != "Waived").ToList();
        if (open.Count == 0) return;
        var last = open[^1];
        last.AdditionalFees = charges;

        foreach (var e in open)
        {
            var billed = e.Amount + e.AdditionalFees;
            e.PaidAmount = Math.Min(received, billed);
            received -= e.PaidAmount;
            e.Discount = Math.Min(discount, billed - e.PaidAmount);
            discount -= e.Discount;
        }
        last.PaidAmount += received;
        last.Discount += discount;

        foreach (var e in open)
        {
            e.BalanceAmount = e.Amount + e.AdditionalFees - e.Discount - e.PaidAmount;
            e.Status = e.BalanceAmount <= 0.5m ? "Paid" : e.PaidAmount > 0 ? "Partial" : "Pending";
        }
    }
}
