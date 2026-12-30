await using var app = Slipway.Server.SlipwayServer.Build(args);
await app.RunAsync();
