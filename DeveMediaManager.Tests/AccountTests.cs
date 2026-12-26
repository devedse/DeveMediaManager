using System.Net;
using System.Net.Http.Json;
using DeveMediaManager.Accounts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeveMediaManager.Tests;

[TestClass]
public class AccountTests
{
    [TestMethod]
    public async Task Only_logging_in_works_without_a_login()
    {
        await using var app = await TestApp.StartAsync();

        var open = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api"))
            .Where(e => e.Metadata.GetMetadata<IAuthorizeData>() is null || e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => e.RoutePattern.RawText!.Trim('/')).Order().ToArray();

        CollectionAssert.AreEqual(new[] { "api/account", "api/account/login", "api/account/setup" }, open);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync("/api/services")).StatusCode);
    }

    [TestMethod]
    public async Task First_visitor_creates_the_only_account()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var status = await client.GetFromJsonAsync<AccountEndpoints.AccountStatus>("/api/account");
        Assert.AreEqual(new AccountEndpoints.AccountStatus(false, "demo"), status);

        var stranger = app.CreateClient();
        Assert.AreEqual(HttpStatusCode.BadRequest, (await stranger.PostAsJsonAsync("/api/account/setup", new { username = "other", password = "other-password" })).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await stranger.PostAsJsonAsync("/api/account/login", new { username = "demo", password = "wrong" })).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await stranger.PostAsJsonAsync("/api/account/login", new { username = "nobody", password = "wrong" })).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await stranger.PostAsJsonAsync("/api/account/login", new { username = "DEMO", password = "demo-password" })).StatusCode);
    }

    [TestMethod]
    public async Task Changing_the_password_logs_out_other_sessions()
    {
        await using var app = await TestApp.StartAsync();
        var here = await app.LoginAsync();
        var elsewhere = app.CreateClient();
        (await elsewhere.PostAsJsonAsync("/api/account/login", new { username = "demo", password = "demo-password" })).EnsureSuccessStatusCode();

        (await here.PostAsJsonAsync("/api/account/password", new { currentPassword = "demo-password", newPassword = "another-password" })).EnsureSuccessStatusCode();

        Assert.AreEqual(HttpStatusCode.OK, (await here.GetAsync("/api/settings")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await elsewhere.GetAsync("/api/settings")).StatusCode);
    }

    [TestMethod]
    public async Task Preferences_are_stored_per_key()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();

        (await client.PutAsJsonAsync("/api/preferences/columns.movies", new[] { "size", "year" })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync("/api/preferences/columns.movies", new[] { "size" })).EnsureSuccessStatusCode();

        Assert.AreEqual("""{"columns.movies":["size"]}""", await client.GetStringAsync("/api/preferences"));
    }
}
