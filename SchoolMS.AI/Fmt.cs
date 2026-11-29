using System.Globalization;
using SchoolMS.AI.Semantic;

namespace SchoolMS.AI;

/// <summary>Indian number / date formatting (₹8,31,803), independent of the server's culture settings.</summary>
public static class Fmt
{
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static readonly NumberFormatInfo Indian = MakeIndian();

    static NumberFormatInfo MakeIndian()
    {
        var n = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
        n.NumberGroupSizes = new[] { 3, 2 };
        return n;
    }

    public static string Number(decimal v) => v.ToString(v == Math.Truncate(v) ? "#,0" : "#,0.##", Indian);
    public static string Money(decimal v) => (v < 0 ? "-₹" : "₹") + Number(Math.Abs(v));

    public static string Value(object? v, FieldType type)
    {
        if (v == null) return "—";
        return type switch
        {
            FieldType.Money => Money(Convert.ToDecimal(v, Inv)),
            FieldType.Number => Number(Convert.ToDecimal(v, Inv)),
            FieldType.Percent => Convert.ToDecimal(v, Inv).ToString("0.#", Inv) + "%",
            FieldType.Date => v is DateTime d ? d.ToString("dd MMM yyyy", Inv) : v.ToString() ?? "—",
            _ => v switch { TimeSpan t => DateTime.Today.Add(t).ToString("h:mm tt", Inv), _ => v.ToString() ?? "—" },
        };
    }
}
