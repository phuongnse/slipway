using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

public class PeopleTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Somebody_who_signs_in_twice_at_once_is_one_person()
    {
        await using var database = await Database.OpenAsync(await Postgres.NewDatabaseAsync(), Cancel);
        var people = database.PeopleOf(Companies.With(Companies.Code));

        var ids = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => people.MeetAsync("issuer", "1", "a", Cancel)));

        Assert.Equal(Assert.Single(ids.Distinct()), Assert.Single(await people.ListAsync(Cancel)).Id);
    }

    [Fact]
    public async Task Whom_another_issuer_calls_the_same_is_somebody_else()
    {
        await using var database = await Database.OpenAsync(await Postgres.NewDatabaseAsync(), Cancel);
        var people = database.PeopleOf(Companies.With(Companies.Code));

        Assert.NotEqual(await people.MeetAsync("issuer", "1", "a", Cancel), await people.MeetAsync("other", "1", "a", Cancel));
    }
}
