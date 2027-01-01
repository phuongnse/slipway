using System.Globalization;
using Slipway.Model;

namespace Slipway.Tests.Model;

public sealed class ApplicationTests
{
    [Theory]
    [InlineData("2026-12-31T16:59:59Z", "2026-12-31")]
    [InlineData("2026-12-31T17:00:00Z", "2027-01-01")]
    public void The_day_is_the_one_where_the_application_is_used(string moment, string expected)
    {
        var application = new Application("permits", ["vi"], TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"), new Dictionary<string, Entity>(),
            new Dictionary<string, Workflow>(), new Dictionary<string, Page>(), new Dictionary<string, Role>(), new Dictionary<string, SignIn>(), new Dictionary<string, Site>());

        Assert.Equal(DateOnly.Parse(expected, CultureInfo.InvariantCulture), application.DayOf(DateTimeOffset.Parse(moment, CultureInfo.InvariantCulture)));
    }
}
