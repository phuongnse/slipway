using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Slipway.Model;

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

    public static void MapApi(this IEndpointRouteBuilder app, string application)
    {
        var api = app.MapGroup($"/api/{application}").RequireAuthorization();
        api.MapGet("/sites/{site}", Results<Ok<SiteView>, NotFound> (string site, [FromServices] Application application, ClaimsPrincipal person, HttpRequest request) =>
            application.Sites.TryGetValue(site, out var found)
                ? TypedResults.Ok(SiteView.Of(application, found, SignIn.PersonOf(person).Roles, LanguageOf(request, application)))
                : TypedResults.NotFound());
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
        app.MapApi("{application}");
        // It knows its addresses only once it has started.
        await app.StartAsync();
        var described = await app.Services.GetRequiredKeyedService<IOpenApiDocumentProvider>("v1").GetOpenApiDocumentAsync();
        return await described.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1);
    }

    /// <summary>The first language of the browser that the application has, or else its own first.</summary>
    private static string LanguageOf(HttpRequest request, Application application) =>
        request.GetTypedHeaders().AcceptLanguage
            .OrderByDescending(wanted => wanted.Quality ?? 1)
            .Select(wanted => wanted.Value.ToString().Split('-')[0].ToLowerInvariant())
            .FirstOrDefault(application.Languages.Contains) ?? application.Languages[0];
}
