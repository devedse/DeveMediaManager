using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Data;
using DeveMediaManager.Library;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Services.Import;

public static class ImportEndpoints
{
    private const int MaximumSize = 256 << 20;
    private const string Reason = "Imported from Maintainerr";

    public record AddressInput(string? Url);

    /// <param name="ConnectedAs">The name of the service here that already has this address.</param>
    public record FoundServiceDto(int Index, string Type, string Name, string Url, string? ConnectedAs);
    public record FoundDto(Guid Id, IReadOnlyList<FoundServiceDto> Services);
    public record ImportInput(IReadOnlyList<int> Services);
    public record ImportedDto(int Index, bool Succeeded, string Message);

    public static void MapImportEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/import/maintainerr");

        // Maintainerr offers a backup of its database to anyone who can reach it, so its address is enough.
        group.MapPost("/address", async (AddressInput input, ServiceHttp http, PendingImports pending, ServiceStore services, AppDbContext db, CancellationToken ct) =>
        {
            var url = input.Url?.Trim().TrimEnd('/') ?? "";
            if (url.Length > 0 && !url.Contains("://")) url = "http://" + url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https")) return Problem("That is not an address. It looks like http://192.168.1.10:6246.");

            var maintainerr = new ServiceEndpoint(0, "maintainerr", "Maintainerr", url, null, null, null);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, ServiceHttp.BuildUri(maintainerr, "/api/settings/database/download"));
                using var response = await http.SendAsync(maintainerr, request, ct);
                if (response.Content.Headers.ContentType?.MediaType == "text/html") return Problem("Maintainerr answered, but without a backup. It may be too old for this. Upload the backup file instead.");
                return await FindAsync(await response.Content.ReadAsStreamAsync(ct), pending, services, db, ct);
            }
            catch (ServiceException ex)
            {
                return Problem(ex.Message);
            }
        });

        group.MapPost("/file", (HttpRequest request, PendingImports pending, ServiceStore services, AppDbContext db, CancellationToken ct) => FindAsync(request.Body, pending, services, db, ct))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaximumSize));

        group.MapPost("/{id:guid}", async (Guid id, ImportInput input, PendingImports pending, ServiceManager manager, SyncWorker sync, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (pending.Find(id) is not { } found) return Problem("This took too long. Start the import again.");
            var results = new List<ImportedDto>();
            foreach (var index in input.Services.Distinct().Where(index => index >= 0 && index < found.Count))
            {
                var result = await manager.AddAsync(found[index], Reason, user.UserName(), ct, syncAfter: false);
                results.Add(new ImportedDto(index, result.Check?.Succeeded == true, result.Invalid ?? result.Check!.Message));
            }

            pending.Remove(id);
            if (results.Any(result => result.Succeeded)) sync.Request("Services were imported from Maintainerr", user.UserName());
            return Results.Ok(results);
        });
    }

    private static async Task<IResult> FindAsync(Stream source, PendingImports pending, ServiceStore services, AppDbContext db, CancellationToken ct)
    {
        try
        {
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            for (int read; (read = await source.ReadAsync(buffer, ct)) > 0;)
            {
                if (memory.Length + read > MaximumSize) return Problem("This file is too big to be a backup of Maintainerr.");
                memory.Write(buffer, 0, read);
            }

            var found = MaintainerrImport.Read(memory.ToArray());
            var connected = await db.ServiceConnections.AsNoTracking().ToListAsync(ct);
            return Results.Ok(new FoundDto(pending.Add(found), found.Select((service, index) => new FoundServiceDto(index, service.Type, service.Name ?? services.FindIntegration(service.Type)!.Definition.Name, service.Url!,
                connected.FirstOrDefault(c => c.Type == service.Type && c.Url.TrimEnd('/').Equals(service.Url!.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))?.Name)).ToList()));
        }
        catch (InvalidDataException ex)
        {
            return Problem(ex.Message);
        }
    }

    private static IResult Problem(string message) => Results.Problem(message, statusCode: StatusCodes.Status400BadRequest);
}
