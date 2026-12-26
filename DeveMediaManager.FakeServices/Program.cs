using DeveMediaManager.FakeServices;

var app = FakeServiceEndpoints.CreateApp(args, FakeLibrary.Create(DateTime.UtcNow));
app.MapGet("/", () => $"Fake services. Connect to e.g. http://localhost:5220/radarr with the key, username and password \"{FakeServiceEndpoints.Secret}\".");
app.Run();
