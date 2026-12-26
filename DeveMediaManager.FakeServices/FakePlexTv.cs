using System.Collections.Concurrent;

namespace DeveMediaManager.FakeServices;

public static partial class FakeServiceEndpoints
{
    /// <summary>
    /// Stands in for plex.tv, so signing in can be tried without a real account. The app uses it when PlexTv:ApiUrl is
    /// /plextv and PlexTv:SignInUrl is /plextv/auth at the address of the fake services.
    /// </summary>
    private static void MapPlexTv(WebApplication app)
    {
        var pins = new ConcurrentDictionary<long, (string Code, bool SignedIn)>();
        var api = app.MapGroup("/plextv/api/v2");

        api.MapPost("/pins", (HttpContext http) =>
        {
            if (http.Request.Headers["X-Plex-Client-Identifier"].Count == 0) return Results.BadRequest();
            var id = 1000 + pins.Count;
            pins[id] = ($"code-{id}", false);
            return Results.Json(new { id, code = pins[id].Code, authToken = (string?)null }, statusCode: 201);
        });
        api.MapGet("/pins/{id:long}", (long id, string code) => pins.TryGetValue(id, out var pin) && pin.Code == code ? Results.Json(new { id, code, authToken = pin.SignedIn ? Secret : null }) : Results.NotFound());

        api.MapGet("/resources", (HttpContext http) => http.Request.Headers["X-Plex-Token"] != Secret ? Results.Unauthorized() : Results.Json(new object[]
        {
            // An old installation with the same name, that still claims the address of the one that replaced it.
            new
            {
                name = "Demo", provides = "server", owned = true, clientIdentifier = "replaced", productVersion = "1.40.0.7998-c29d4c0c8", lastSeenAt = DateTime.UtcNow.AddDays(-200), connections = new object[]
                {
                    new { protocol = "http", address = "127.0.0.1", port = http.Request.Host.Port, uri = $"http://{http.Request.Host}/plex", local = true, relay = false }
                }
            },
            new
            {
                name = "Demo", provides = "server", owned = true, clientIdentifier = PlexServerId, productVersion = "1.43.0.10162-b67a664ef", lastSeenAt = DateTime.UtcNow, connections = new object[]
                {
                    new { protocol = "http", address = "127.0.0.1", port = http.Request.Host.Port, uri = $"http://{http.Request.Host}/plex", local = true, relay = false },
                    new { protocol = "https", address = "203.0.113.5", port = 32400, uri = "http://127.0.0.1:1", local = false, relay = false }
                }
            },
            new { name = "Server of a friend", provides = "server", owned = false, clientIdentifier = "friend", productVersion = "1.43.0", connections = Array.Empty<object>() },
            new { name = "Phone", provides = "client,player", owned = true, clientIdentifier = "phone", productVersion = "2026.1", connections = Array.Empty<object>() }
        }));
        api.MapDelete("/users/signout", () => Results.NoContent());

        // The real page also gets its input after the #.
        app.MapGet("/plextv/auth", () => Results.Content("""
            <!doctype html><title>Sign in</title>
            <body style="font-family:sans-serif;background:#1f2326;color:#eee;display:grid;place-content:center;height:90vh;text-align:center">
            <h1>Not the real Plex</h1><p>This page stands in for plex.tv during development.</p>
            <button id="ok" style="padding:12px 24px;font-size:16px">Sign in as the demo user</button>
            <script>
              document.getElementById('ok').onclick = async () => {
                const code = new URLSearchParams(location.hash.slice(2)).get('code');
                await fetch('/plextv/approve?code=' + encodeURIComponent(code), { method: 'POST' });
                document.body.innerHTML = '<h1>Signed in</h1><p>You can close this window.</p>';
              };
            </script>
            """, "text/html"));
        app.MapPost("/plextv/approve", (string code) =>
        {
            foreach (var pin in pins.Where(pin => pin.Value.Code == code)) pins[pin.Key] = (code, true);
        });
    }
}
