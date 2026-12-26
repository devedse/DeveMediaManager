using System.Net;
using System.Net.Http.Json;
using DeveMediaManager.Accounts;
using DeveMediaManager.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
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
    public async Task First_visitor_creates_the_first_account()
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

    [TestMethod]
    public async Task Logins_are_logged_without_what_was_typed()
    {
        await using var app = await TestApp.StartAsync();
        await app.LoginAsync();
        var client = app.CreateClient();
        await TryAsync("demo", "wrong");
        await TryAsync("my-secret-password", "wrong");
        await TryAsync("demo", "wrong again");

        var failed = await app.QueryAsync(db => db.Activities.Where(a => a.Title == "Failed login").ToListAsync());
        Assert.HasCount(1, failed, "attempts that belong together are one entry");
        StringAssert.Contains(failed[0].Summary, "3 failed attempts");
        Assert.AreEqual(ActivityStatus.Warning, failed[0].Status);
        Assert.IsFalse(await app.QueryAsync(db => db.Activities.AnyAsync(a => a.Summary!.Contains("my-secret-password"))));

        await TryAsync("demo", TestApp.Password);
        CollectionAssert.Contains(await app.ActivityTitlesAsync(), "Log in");
        await TryAsync("demo", "wrong");
        Assert.AreEqual(2, (await app.ActivityTitlesAsync()).Count(t => t == "Failed login"), "after a login that worked, it starts over");

        Task<HttpResponseMessage> TryAsync(string username, string password) => client.PostAsJsonAsync("/api/account/login", new { username, password });
    }

    [TestMethod]
    public async Task Accounts_can_be_added_and_removed()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var added = await (await client.PostAsJsonAsync("/api/account/users", new { username = "second", password = "second-password" })).Content.ReadFromJsonAsync<AccountEndpoints.UserDto>();
        Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/account/users", new { username = "SECOND", password = "second-password" })).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/account/users", new { username = "third", password = "short" })).StatusCode);

        var second = app.CreateClient();
        (await second.PostAsJsonAsync("/api/account/login", new { username = "second", password = "second-password" })).EnsureSuccessStatusCode();
        var users = (await second.GetFromJsonAsync<List<AccountEndpoints.UserDto>>("/api/account/users"))!;
        CollectionAssert.AreEqual(new[] { ("demo", false), ("second", true) }, users.Select(u => (u.Username, u.IsYou)).ToList());
        Assert.AreEqual(HttpStatusCode.BadRequest, (await second.DeleteAsync($"/api/account/users/{added!.Id}")).StatusCode, "not your own");

        Assert.AreEqual(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/account/users/{added.Id}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/settings")).StatusCode, "logged out right away");
    }

    [TestMethod]
    public async Task A_forgotten_password_can_be_reset()
    {
        await using var app = await TestApp.StartAsync();
        Assert.AreEqual(1, await PasswordReset.RunAsync(app.Services, null, TextWriter.Null), "there is no account yet");
        var client = await app.LoginAsync();

        var output = new StringWriter();
        Assert.AreEqual(1, await PasswordReset.RunAsync(app.Services, "nobody", output));
        StringAssert.Contains(output.ToString(), "demo");

        output = new StringWriter();
        Assert.AreEqual(0, await PasswordReset.RunAsync(app.Services, null, output));
        var password = output.ToString().Split("is: ")[1].Split(["\r", "\n"], StringSplitOptions.None)[0];
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/settings")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/account/login", new { username = "demo", password = TestApp.Password })).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/account/login", new { username = "demo", password })).StatusCode);
        CollectionAssert.Contains(await app.ActivityTitlesAsync(), "Reset password");
    }
}
