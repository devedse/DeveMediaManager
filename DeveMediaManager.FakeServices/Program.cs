using DeveMediaManager.FakeServices;

var library = FakeLibrary.Create(DateTime.UtcNow);
var app = FakeServiceEndpoints.CreateApp(args, library);
if (app.Configuration["MediaRoot"] is { Length: > 0 } root) library.CreateFiles(root);
app.MapGet("/", () => $"Fake services. Connect to e.g. http://localhost:5220/radarr with the key, username and password \"{FakeServiceEndpoints.Secret}\".");
// For the browser tests: makes a service misbehave, or solves that again.
app.MapPost("/faults/{service}/{fault?}", (string service, FakeFault? fault) =>
{
    if (fault is null) library.Faults.TryRemove(service, out _);
    else library.Faults[service] = fault.Value;
});
app.Run();
