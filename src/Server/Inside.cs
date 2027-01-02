using System.Diagnostics;
using Microsoft.AspNetCore.DataProtection;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>
/// A part of the server that has sign-ins and addresses of its own: one release of an application, or Studio. None of
/// them gets to know what another one has.
/// </summary>
internal static class Inside
{
    /// <param name="server">What the whole server has, which every part gets from there.</param>
    /// <param name="beginning">The address at which people begin there.</param>
    /// <param name="language">In which it speaks when Slipway speaks none of the browser.</param>
    /// <param name="own">Adds what only this part has.</param>
    public static ServiceProvider ServicesOf(IServiceProvider server, string beginning, string language, Action<IServiceCollection> own)
    {
        var environment = server.GetRequiredService<IWebHostEnvironment>();
        var services = new ServiceCollection();
        services.AddSingleton(server.GetRequiredService<ILoggerFactory>());
        services.AddSingleton(server.GetRequiredService<DiagnosticListener>());
        services.AddSingleton<IHostEnvironment>(environment);
        services.AddLogging();
        services.AddRouting();
        services.AddSingleton(server.GetRequiredService<Database>().Accounts);
        own(services);
        // After those of the part, so that it counts. With keys of its own, a release could not read the cookies that another one wrote.
        services.AddSingleton(server.GetRequiredService<IDataProtectionProvider>());
        services.AddAuthorization();
        services.AddApi();
        services.AddScreen(environment.WebRootPath, beginning, language);
        return services.BuildServiceProvider();
    }

    public static async Task ServeAsync(ServiceProvider services, RequestDelegate serve, HttpContext context)
    {
        var ofServer = context.RequestServices;
        await using var scope = services.CreateAsyncScope();
        context.RequestServices = scope.ServiceProvider;
        try
        {
            await serve(context);
        }
        finally
        {
            context.RequestServices = ofServer;
        }
    }
}
