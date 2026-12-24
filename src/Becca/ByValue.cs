using System.Globalization;
using System.Net;

namespace ModernIIS.Becca;

/// <summary>Orders what a list shows the way a person would: 9% before 100%, and 900 KB before 1.5 MB. Empty cells come first, then numbers, then text.</summary>
public sealed class ByValue : IComparer<string>
{
    public static readonly ByValue Order = new();
    private static readonly Dictionary<string, double> Units = new()
    {
        [""] = 1, ["%"] = 1, ["ms"] = 1, ["s"] = 1000, ["B"] = 1, ["KB"] = 1024, ["MB"] = 1024 * 1024, ["GB"] = 1024.0 * 1024 * 1024,
    };

    public int Compare(string? a, string? b)
    {
        var (first, second) = (Read(a), Read(b));
        var kind = first.Kind.CompareTo(second.Kind);
        if (kind != 0) return kind;
        return first.Kind == 1 ? first.Number.CompareTo(second.Number) : string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
    }

    private static (int Kind, double Number) Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (0, 0);
        text = text.Trim();
        var end = text.Length;
        while (end > 0 && (char.IsAsciiLetter(text[end - 1]) || text[end - 1] == '%')) end--;
        // 192.168.1.10 is no number, although some languages write a thousand as 1.000.
        return Units.TryGetValue(text[end..], out var unit) && double.TryParse(text[..end].Trim(), NumberStyles.Number, CultureInfo.CurrentCulture, out var number) && !(text.Count(c => c == '.') == 3 && IPAddress.TryParse(text, out _))
            ? (1, number * unit) : (2, 0);
    }
}
