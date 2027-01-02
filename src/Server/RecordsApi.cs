using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>
/// The addresses at which the records of an application are listed, added and changed. Whoever shows a site says with each
/// request of which release that is. When there is a newer one, their form can lack what a record needs now, so they
/// have to load the site again.
/// </summary>
internal static class RecordsApi
{
    private const string OfRelease = "Slipway-Release";

    /// <summary>Tells a page of another release than this one that it is old, at whichever address it asks for something.</summary>
    public static void UseOfRelease(this IApplicationBuilder app, int release) => app.Use((context, next) =>
        context.Request.Path.StartsWithSegments("/api")
            && context.Request.Headers.TryGetValue(OfRelease, out var shown) && shown != release.ToString(CultureInfo.InvariantCulture)
                ? Tell(Refusal.NewRelease, []).ExecuteAsync(context)
                : next(context));

    public static void MapRecords(this IEndpointRouteBuilder api)
    {
        var records = api.MapGroup("/records/{entity}").AddEndpointFilter(TellRefusalAsync);
        foreach (var status in _statuses.Values.Distinct())
        {
            records.WithMetadata(new ProducesResponseTypeMetadata(status, typeof(Refused), ["application/json"]));
        }

        records.MapGet("", async Task<Results<Ok<Listed>, BadRequest, NotFound>> (
            string entity, [FromServices] Records from, [FromServices] Application application, ClaimsPrincipal person, CancellationToken cancel,
            string? list = null, string? sort = null, bool descending = false, int page = 0) =>
        {
            if (page < 0)
            {
                return TypedResults.BadRequest();
            }

            var table = list is null ? null : ListName.Find(application, entity, list);
            if (list is not null && table is null)
            {
                return TypedResults.NotFound();
            }

            var (found, total) = await from.ListAsync(SignIn.PersonOf(person), entity, new RecordOrder(sort, descending), page, table?.Only, cancel);
            return TypedResults.Ok(new Listed([.. found.Select(ListedRecord.Of)], total, Records.PageSize));
        });
        records.MapGet("/{id:guid}", async (string entity, Guid id, [FromServices] Records from, ClaimsPrincipal person, CancellationToken cancel) =>
            TypedResults.Ok(ShownRecord.Of(await from.FindAsync(SignIn.PersonOf(person), entity, id, cancel))));

        records.MapGet("/{id:guid}/history", async Task<Results<Ok<ShownHistory>, BadRequest>> (
            string entity, Guid id, [FromServices] Records from, [FromServices] Application application, ClaimsPrincipal person, HttpRequest request, CancellationToken cancel, int page = 0) =>
            page < 0
                ? TypedResults.BadRequest()
                : TypedResults.Ok(ShownHistory.Of(await from.HistoryAsync(SignIn.PersonOf(person), entity, id, page, cancel), application, BrowserLanguage.Of(request, application))));

        records.MapGet("/choices", async (string entity, [FromServices] Records from, ClaimsPrincipal person, CancellationToken cancel, string search = "") =>
            TypedResults.Ok(await from.SearchAsync(SignIn.PersonOf(person), entity, search, cancel)));

        // These take JSON only. A form of another site cannot send that, and a browser asks before a script of one may.
        records.MapPost("", async Task<Results<Created<RecordVersion>, BadRequest>> (string entity, Added added, [FromServices] Records to, ClaimsPrincipal person, CancellationToken cancel) =>
            Entered(added.Values, added.Rows) is { } entered
                ? TypedResults.Created((string?)null, await to.CreateAsync(SignIn.PersonOf(person), entity, entered, cancel))
                : TypedResults.BadRequest());
        records.MapPatch("/{id:guid}", async Task<Results<Ok<RecordVersion>, BadRequest>> (string entity, Guid id, Changed changed, [FromServices] Records to, ClaimsPrincipal person, CancellationToken cancel) =>
            Entered(changed.Values, changed.Rows) is { } entered
                ? TypedResults.Ok(await to.UpdateAsync(SignIn.PersonOf(person), entity, new RecordVersion(id, changed.Version), entered, cancel))
                : TypedResults.BadRequest());
        records.MapPost("/{id:guid}/workflows/{workflow}", async (string entity, Guid id, string workflow, Run run, [FromServices] Records on, ClaimsPrincipal person, CancellationToken cancel) =>
            TypedResults.Ok(await on.RunAsync(SignIn.PersonOf(person), entity, new RecordVersion(id, run.Version), workflow, run.Values, cancel)));
    }

    /// <returns>What was sent, or null when a list or a row in it is null. .NET refuses that only where a type itself says so.</returns>
    private static EnteredRecord? Entered(IReadOnlyDictionary<string, string?> values, IReadOnlyDictionary<string, IReadOnlyList<EnteredRow>>? rows)
    {
        rows ??= new Dictionary<string, IReadOnlyList<EnteredRow>>();
        return rows.Values.All(kind => kind?.All(row => row is not null) == true) ? new EnteredRecord(values, rows) : null;
    }

    private static readonly Dictionary<Refusal, int> _statuses = new()
    {
        [Refusal.NotAllowed] = StatusCodes.Status403Forbidden,
        [Refusal.NotFound] = StatusCodes.Status404NotFound,
        [Refusal.Changed] = StatusCodes.Status409Conflict,
        [Refusal.NotNow] = StatusCodes.Status409Conflict,
        [Refusal.Values] = StatusCodes.Status422UnprocessableEntity,
        [Refusal.NewRelease] = StatusCodes.Status409Conflict,
    };

    private static async ValueTask<object?> TellRefusalAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (OldReleaseException)
        {
            // What was entered has been read already, so this cannot begin again by itself.
            return Tell(Refusal.NewRelease, []);
        }
        catch (RefusedRecordException refused)
        {
            return Tell(refused.Refusal, refused.Problems);
        }
    }

    private static JsonHttpResult<Refused> Tell(Refusal refusal, IReadOnlyList<FieldProblem> problems) => TypedResults.Json(new Refused(refusal, problems), statusCode: _statuses[refusal]);
}

/// <param name="Total">How many there are on all pages.</param>
/// <param name="PageSize">How many there are on a page that is full.</param>
internal sealed record Listed(IReadOnlyList<ListedRecord> Records, long Total, int PageSize);

/// <param name="References">What people see of each record and person that this one refers to, by the field that does.</param>
/// <param name="MayUpdate">Whether the person can update it as it is now.</param>
internal sealed record ListedRecord(Guid Id, long Version, IReadOnlyDictionary<string, string?> Values, IReadOnlyDictionary<string, string> References, bool MayUpdate)
{
    public static ListedRecord Of(Record record) => new(record.Version.Id, record.Version.Version, record.Values, record.References, record.MayUpdate);
}

/// <param name="Title">What people know it by, or nothing when the application does not say that.</param>
/// <param name="Rows">Those of each kind in their order.</param>
/// <param name="Workflows">The names of those that the person can run on it as it is now.</param>
internal sealed record ShownRecord(
    Guid Id,
    long Version,
    IReadOnlyDictionary<string, string?> Values,
    IReadOnlyDictionary<string, string> References,
    bool MayUpdate,
    string Title,
    IReadOnlyDictionary<string, IReadOnlyList<ShownRow>> Rows,
    IReadOnlyList<string> Workflows)
{
    public static ShownRecord Of(FullRecord record) => new(
        record.Version.Id,
        record.Version.Version,
        record.Values,
        record.References,
        record.MayUpdate,
        record.Title,
        record.Rows.ToDictionary(kind => kind.Key, kind => (IReadOnlyList<ShownRow>)[.. kind.Value.Select(row => new ShownRow(row.Id, row.Values, row.References))]),
        record.Workflows);
}

internal sealed record ShownRow(Guid Id, IReadOnlyDictionary<string, string?> Values, IReadOnlyDictionary<string, string> References);

/// <param name="Entries">The newest first.</param>
/// <param name="References">What people see now of each record or person that a value refers to, by its id.</param>
/// <param name="Workflows">What people call each workflow in the entries, by its name. One that the application no longer has is not there.</param>
/// <param name="Total">How many there are on all pages.</param>
/// <param name="PageSize">How many there are on a page that is full.</param>
internal sealed record ShownHistory(
    IReadOnlyList<HistoryEntry> Entries, IReadOnlyDictionary<string, string> References, IReadOnlyDictionary<string, string> Workflows, long Total, int PageSize)
{
    public static ShownHistory Of(HistoryPage page, Application application, string language) => new(
        page.Entries,
        page.References,
        page.Entries.Select(entry => entry.Workflow).OfType<string>().Distinct().Where(application.Workflows.ContainsKey).ToDictionary(name => name, name => application.Workflows[name].Label[language]),
        page.Total,
        Records.HistoryPageSize);
}

/// <param name="Rows">All rows of each kind, none of which has an id yet. A kind that is not named has none.</param>
internal sealed record Added(IReadOnlyDictionary<string, string?> Values, IReadOnlyDictionary<string, IReadOnlyList<EnteredRow>>? Rows = null);

/// <param name="Version">The version that the person saw.</param>
/// <param name="Values">Only the fields that are to change.</param>
/// <param name="Rows">Only the kinds of rows that are to change. Such a kind has all its rows, and one that it leaves out is removed.</param>
internal sealed record Changed(long Version, IReadOnlyDictionary<string, string?> Values, IReadOnlyDictionary<string, IReadOnlyList<EnteredRow>>? Rows = null);

/// <param name="Version">The version that the person saw.</param>
/// <param name="Values">What was entered for each field that the workflow asks for.</param>
internal sealed record Run(long Version, IReadOnlyDictionary<string, string?> Values);

internal sealed record Refused(Refusal Refusal, IReadOnlyList<FieldProblem> Problems);
