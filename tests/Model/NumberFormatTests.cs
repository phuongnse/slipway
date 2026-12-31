using Slipway.Model;

namespace Slipway.Tests.Model;

public sealed class NumberFormatTests
{
    private static readonly TimeZoneInfo _vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    [Theory]
    [InlineData("D-{year}-{0000}", 1, "D-2026-0001")]
    [InlineData("D-{year}-{0000}", 10000, "D-2026-10000")]
    [InlineData("HS{000000}", 42, "HS000042")]
    [InlineData("{0}/{year}/GP", 12, "12/2026/GP")]
    [InlineData("{000}", 7, "007")]
    public void A_number_looks_as_its_format_says(string format, long count, string expected) =>
        Assert.Equal(expected, NumberOf(format, new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), count));

    [Theory]
    [InlineData("2026-12-31T16:59:59Z", "D-2026-1")]
    [InlineData("2026-12-31T17:00:00Z", "D-2027-1")]
    public void The_year_is_the_one_where_the_application_is_used(string moment, string expected) =>
        Assert.Equal(expected, NumberOf("D-{year}-{0}", DateTimeOffset.Parse(moment, System.Globalization.CultureInfo.InvariantCulture), 1));

    [Fact]
    public void More_zeros_do_not_begin_a_new_count()
    {
        var now = DateTimeOffset.UtcNow;

        Assert.Equal(NumberFormat.Parse("D-{000}")!.Around(now, _vietnam), NumberFormat.Parse("D-{0000}")!.Around(now, _vietnam));
        Assert.NotEqual(NumberFormat.Parse("D-{000}")!.Around(now, _vietnam), NumberFormat.Parse("E-{000}")!.Around(now, _vietnam));
    }

    [Theory]
    [InlineData("D-2026")]
    [InlineData("D-{year}")]
    [InlineData("{000}-{000}")]
    [InlineData("D-{}")]
    [InlineData("D-{001}")]
    [InlineData("D-{0000000000}")]
    [InlineData("D-{Year}-{0}")]
    [InlineData("D-{company}-{0}")]
    [InlineData("D-{0")]
    [InlineData("D}-{0}")]
    [InlineData("D\0-{0}")]
    [InlineData("D-{0}\n")]
    [InlineData("A text that is longer than forty letters {0}")]
    public void What_is_no_format_is_none(string text) => Assert.Null(NumberFormat.Parse(text));

    private static string NumberOf(string format, DateTimeOffset at, long count)
    {
        var read = NumberFormat.Parse(format)!;
        return read.Number(read.Around(at, _vietnam), count);
    }
}
