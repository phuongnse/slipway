using Slipway.Model;

namespace Slipway.Tests.Model;

public sealed class NumberFormatTests
{
    private static readonly DateOnly _day = new(2026, 12, 31);

    [Theory]
    [InlineData("D-{year}-{0000}", 1, "D-2026-0001")]
    [InlineData("D-{year}-{0000}", 10000, "D-2026-10000")]
    [InlineData("HS{000000}", 42, "HS000042")]
    [InlineData("{0}/{year}/GP", 12, "12/2026/GP")]
    [InlineData("{000}", 7, "007")]
    public void A_number_looks_as_its_format_says(string format, long count, string expected) =>
        Assert.Equal(expected, NumberOf(format, count));

    [Fact]
    public void More_zeros_do_not_begin_a_new_count()
    {
        Assert.Equal(NumberFormat.Parse("D-{000}")!.Around(_day), NumberFormat.Parse("D-{0000}")!.Around(_day));
        Assert.NotEqual(NumberFormat.Parse("D-{000}")!.Around(_day), NumberFormat.Parse("E-{000}")!.Around(_day));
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

    private static string NumberOf(string format, long count)
    {
        var read = NumberFormat.Parse(format)!;
        return read.Number(read.Around(_day), count);
    }
}
