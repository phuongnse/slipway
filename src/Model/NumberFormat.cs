using System.Globalization;
using System.Text.RegularExpressions;

namespace Slipway.Model;

/// <summary>How the numbers look that Slipway gives to records, such as D-{year}-{0000}: text, a counter, and the year where it is wanted.</summary>
public sealed partial class NumberFormat
{
    private const int Longest = 40;

    /// <summary>
    /// No number has more characters: writing each letter of a format in the one way that is kept makes at most three of
    /// it, and what is counted has at most 19 digits.
    /// </summary>
    public const int LongestNumber = (3 * Longest) + 19;

    private const string Year = "{year}";

    private readonly string _before;
    private readonly string _after;
    private readonly int _digits;

    private NumberFormat(string before, int digits, string after)
    {
        _before = before;
        _digits = digits;
        _after = after;
    }

    /// <returns>The format, or null when it is none.</returns>
    public static NumberFormat? Parse(string text)
    {
        var match = Form().Match(text);
        return match.Success && text.Length <= Longest
            ? new NumberFormat(match.Groups["before"].Value.Normalize(), match.Groups["zeros"].Length, match.Groups["after"].Value.Normalize())
            : null;
    }

    /// <summary>
    /// What stands around the counter at a moment, such as "D-2026-{}". Numbers are counted apart for each such text, so
    /// they begin again when it changes. How many zeros the format has is no part of it.
    /// </summary>
    public string Around(DateTimeOffset at, TimeZoneInfo zone)
    {
        var year = TimeZoneInfo.ConvertTime(at, zone).Year.ToString("0000", CultureInfo.InvariantCulture);
        return $"{_before.Replace(Year, year, StringComparison.Ordinal)}{{}}{_after.Replace(Year, year, StringComparison.Ordinal)}";
    }

    /// <param name="around">What <see cref="Around"/> gave.</param>
    /// <param name="count">When it has more digits than the format has zeros, the number becomes longer.</param>
    public string Number(string around, long count) =>
        around.Replace("{}", count.ToString(CultureInfo.InvariantCulture).PadLeft(_digits, '0'), StringComparison.Ordinal);

    // No character that is not to be seen: the database cannot hold each of them, and nobody could type one to search.
    [GeneratedRegex(@"^(?<before>([^{}\p{C}]|\{year\})*)\{(?<zeros>0{1,9})\}(?<after>([^{}\p{C}]|\{year\})*)\z", RegexOptions.ExplicitCapture)]
    private static partial Regex Form();
}
