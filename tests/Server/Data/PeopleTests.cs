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

    [Fact]
    public async Task A_session_is_over_when_its_time_is_and_is_not_kept_for_ever()
    {
        var address = await Postgres.NewDatabaseAsync();
        await using var database = await Database.OpenAsync(address, Cancel);
        var people = database.PeopleOf(Companies.With(Companies.Code));
        var person = await people.MeetAsync("issuer", "1", "a", Cancel);

        var over = await people.StartSessionAsync(person, "staff", TimeSpan.FromSeconds(-1), Cancel);
        Assert.Null(await people.FindAsync(over, "staff"));

        var open = await people.StartSessionAsync(person, "staff", TimeSpan.FromHours(1), Cancel);
        Assert.Equal(person, (await people.FindAsync(open, "staff"))?.Id);

        // The one that is left is the open one, or this would fail.
        await Postgres.RunAsync(address, "ALTER TABLE slipway.session ADD CHECK (until > now())");
    }

    [Fact]
    public async Task A_session_is_worth_nothing_for_another_sign_in_or_another_application()
    {
        var address = await Postgres.NewDatabaseAsync();
        await using var database = await Database.OpenAsync(address, Cancel);
        var application = Companies.With(Companies.Code);
        var people = database.PeopleOf(application);
        var session = await people.StartSessionAsync(await people.MeetAsync("issuer", "1", "a", Cancel), "staff", TimeSpan.FromHours(1), Cancel);

        Assert.NotNull(await people.FindAsync(session, "staff"));
        Assert.Null(await people.FindAsync(session, "guests"));
        Assert.Null(await database.PeopleOf(application with { Name = "other" }).FindAsync(session, "staff"));

        // As one is that an older Slipway has begun.
        await Postgres.RunAsync(address, "UPDATE slipway.session SET application = NULL, sign_in = NULL");
        Assert.Null(await people.FindAsync(session, "staff"));
    }
}
