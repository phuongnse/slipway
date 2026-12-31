using System.Security.Claims;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>The addresses at which the records of an application are listed, added and changed, for whoever is signed in.</summary>
internal static class RecordsApi
{
    public static void MapRecords(this IEndpointRouteBuilder app, string application)
    {
        var records = app.MapGroup($"/api/{application}/records/{{entity}}").RequireAuthorization().AddEndpointFilter(TellRefusalAsync);
        records.MapGet("", async (string entity, Records from, ClaimsPrincipal person, CancellationToken cancel, int page = 0) =>
        {
            if (page < 0)
            {
                return Results.BadRequest();
            }

            var (found, total) = await from.ListAsync(SignIn.RolesOf(person), entity, page, cancel);
            return Results.Ok(new Listed([.. found.Select(record => new ListedRecord(record.Version.Id, record.Version.Version, record.Values))], total));
        });

        // Both take JSON only. A form of another site cannot send that, and a browser asks before a script of one may.
        records.MapPost("", async (string entity, Added added, Records to, ClaimsPrincipal person, CancellationToken cancel) =>
            Results.Json(await to.CreateAsync(SignIn.RolesOf(person), entity, added.Values, cancel), statusCode: StatusCodes.Status201Created));
        records.MapPatch("/{id:guid}", async (string entity, Guid id, Changed changed, Records to, ClaimsPrincipal person, CancellationToken cancel) =>
            Results.Ok(await to.UpdateAsync(SignIn.RolesOf(person), entity, new RecordVersion(id, changed.Version), changed.Values, cancel)));
    }

    private static async ValueTask<object?> TellRefusalAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (RefusedRecordException refused)
        {
            return Results.Json(new Refused(refused.Refusal, refused.Problems), statusCode: refused.Refusal switch
            {
                Refusal.NotAllowed => StatusCodes.Status403Forbidden,
                Refusal.NotFound => StatusCodes.Status404NotFound,
                Refusal.Changed => StatusCodes.Status409Conflict,
                Refusal.Values => StatusCodes.Status422UnprocessableEntity,
                _ => throw new InvalidOperationException($"No status stands for {refused.Refusal}."),
            });
        }
    }

    private sealed record Listed(IReadOnlyList<ListedRecord> Records, long Total);

    private sealed record ListedRecord(Guid Id, long Version, IReadOnlyDictionary<string, string?> Values);

    private sealed record Added(IReadOnlyDictionary<string, string?> Values);

    /// <param name="Version">The version that the person saw.</param>
    /// <param name="Values">Only the fields that are to change.</param>
    private sealed record Changed(long Version, IReadOnlyDictionary<string, string?> Values);

    private sealed record Refused(Refusal Refusal, IReadOnlyList<FieldProblem> Problems);
}
