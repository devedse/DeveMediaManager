var builder = DistributedApplication.CreateBuilder(args);

// Stand-ins for Plex, Sonarr, Radarr and the others, with made-up titles, so the app can be developed without real ones.
builder.AddDotnetProject("fakeservices", "../DeveMediaManager.FakeServices/DeveMediaManager.FakeServices.csproj");

var api = builder.AddDotnetProject("api", "../DeveMediaManager/DeveMediaManager.csproj");

builder.AddViteApp("web", "../DeveMediaManager.Web")
    .WithReference(api)
    .WaitFor(api);

builder.Build().Run();
