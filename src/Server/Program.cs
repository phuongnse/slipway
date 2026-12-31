using Slipway.Server;

try
{
    if (args is [var word, ..] && !word.StartsWith('-'))
    {
        return await Commands.RunAsync(args);
    }

    await using var app = await SlipwayServer.BuildAsync(args);
    await app.RunAsync();
    return 0;
}
catch (RefusedApplicationException refused)
{
    await Console.Error.WriteLineAsync(refused.Message);
    return 1;
}
