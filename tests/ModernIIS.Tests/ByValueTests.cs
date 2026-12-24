using System.Globalization;
using ModernIIS.Becca;
using Xunit;

namespace ModernIIS.Tests;

public class ByValueTests
{
    [Theory]
    [InlineData("en-US", "", "0%", "9%", "85%", "100%")]
    [InlineData("en-US", "85", "900", "1,200", "10,000")]
    [InlineData("nl-NL", "85", "900", "1.200", "10.000")]
    [InlineData("en-US", "", "9 ms", "850 ms", "1.2 s", "12 s")]
    [InlineData("nl-NL", "850 ms", "1,2 s", "12 s")]
    [InlineData("en-US", "900 B", "12 KB", "900 KB", "1.5 MB", "1,024 MB")]
    [InlineData("nl-NL", "443", "192.168.1.10", "Photos", "zeerg.com")]
    [InlineData("en-US", "08:59:10", "10:00:00", "Kiosk", "network")]
    public void Lists_are_sorted_by_value(string culture, params string[] expected)
    {
        var before = CultureInfo.CurrentCulture;
        // The tests run without the languages of the computer, as the server does.
        var numbers = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        if (culture == "nl-NL") (numbers.NumberFormat.NumberDecimalSeparator, numbers.NumberFormat.NumberGroupSeparator) = (",", ".");
        CultureInfo.CurrentCulture = numbers;
        try { Assert.Equal(expected, expected.Reverse().Order(ByValue.Order)); }
        finally { CultureInfo.CurrentCulture = before; }
    }
}
