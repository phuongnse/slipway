using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>What the browser asks the server for, all below /api and for whoever is signed in.</summary>
internal static class Api
{
    public static void AddApi(this IServiceCollection services) => services.ConfigureHttpJsonOptions(options =>
    {
        options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
        // What a type says has to be there is refused when it is not, instead of being null.
        options.SerializerOptions.RespectNullableAnnotations = true;
        options.SerializerOptions.RespectRequiredConstructorParameters = true;
    });

    /// <summary>
    /// Each site has all of it below an address of its own, which says through which sign-in somebody has to have come.
    /// What they may do there does not depend on the site, only on their roles.
    /// </summary>
    public static void MapApi(this IEndpointRouteBuilder app, Application application)
    {
        foreach (var (name, site) in application.Sites)
        {
            app.MapGroup($"/api{Screen.PathOf(application.Name)}/{name}").RequireAuthorization(policy => policy.AddAuthenticationSchemes(site.SignIn).RequireAuthenticatedUser()).MapSite(name);
        }
    }

    private static void MapSite(this RouteGroupBuilder api, string site)
    {
        api.MapGet("", async ([FromServices] Application application, [FromServices] Records records, ClaimsPrincipal person, HttpRequest request, CancellationToken cancel) =>
        {
            var who = SignIn.PersonOf(person);
            return TypedResults.Ok(SiteView.Of(records.Release, application, application.Sites[site], who, BrowserLanguage.Of(request, application), await records.FindOwnAsync(who, cancel)));
        });
        api.MapRecords();
    }

    /// <summary>Describes all this with OpenAPI. The types of the browser are made from it, so that nobody writes them a second time.</summary>
    public static async Task<string> DescribeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAuthorization();
        builder.Services.AddApi();
        builder.Services.AddOpenApi(options => options.AddSchemaTransformer((schema, context, _) =>
        {
            // .NET does not tell that the values of fields can be null, since it cannot see that in a type like this.
            if (context.JsonTypeInfo.Type == typeof(IReadOnlyDictionary<string, string?>) && schema.AdditionalProperties is OpenApiSchema value)
            {
                value.Type |= JsonSchemaType.Null;
            }

            return Task.CompletedTask;
        }));
        await using var app = builder.Build();
        app.MapGroup($"/api{Screen.PathOf("{application}")}/{{site}}").MapSite("");
        app.MapGroup($"/api{Studio.PathOf("{application}")}").MapStudio();
        // It knows its addresses only once it has started.
        await app.StartAsync();
        var described = await app.Services.GetRequiredKeyedService<IOpenApiDocumentProvider>("v1").GetOpenApiDocumentAsync();
        return await described.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1);
    }
}
