using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Disk;

public static class FolderEndpoints
{
    /// <param name="Service">What the service calls the folder.</param>
    /// <param name="Here">Where it is in the media folder.</param>
    public record FolderDto(string Service, string Here, int Matches, bool IsCertain, bool IsChosen);

    /// <param name="WasLookedFor">Whether the app already looked for its folders. Then having none means that nothing was found.</param>
    public record ServiceFoldersDto(int Id, string Type, string Name, bool WasLookedFor, IReadOnlyList<FolderDto> Folders);

    /// <param name="WasThere">Whether it isn't there now, and was before. Rules wait for it then.</param>
    /// <param name="CanWrite">Whether this app may change files, as far as the folder itself tells.</param>
    /// <param name="Hidden">The folders of the library that this app can't see. As long as there are any, no leftover or torrent goes.</param>
    public record FoldersDto(string Root, bool IsThere, bool WasThere, bool CanWrite, long FreeBytes, long TotalBytes, IReadOnlyList<HiddenFolder> Hidden, IReadOnlyList<ServiceFoldersDto> Services);
    public record FolderChoice(string Service, string Here);

    public static void MapFolderEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/folders", async (AppDbContext db, ServiceStore services, FolderSettings folders, MediaDisk disk, CancellationToken ct) =>
        {
            var list = new List<ServiceFoldersDto>();
            foreach (var connection in (await db.ServiceConnections.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct)).Where(c => services.FindIntegration(c.Type) is ILibrarySource or IMediaServer or IDownloadSource))
            {
                var chosen = await folders.GetChosenAsync(connection.Id, ct);
                var found = (await folders.GetFoundAsync(connection.Id, ct)).Where(folder => chosen.All(own => own.Service != folder.Service)).Take(4);
                list.Add(new ServiceFoldersDto(connection.Id, connection.Type, connection.Name, await folders.WasLookedForAsync(connection.Id, ct), [.. chosen.Select(f => new FolderDto(f.Service, f.Here, 0, true, true)), .. found.Select(f => new FolderDto(f.Service, f.Here, f.Matches, f.IsCertain, false))]));
            }

            var (free, total) = disk.IsThere ? disk.GetSpace() : (0, 0);
            return new FoldersDto(disk.Root, disk.IsThere, !disk.IsThere && await folders.WasThereAsync(ct), disk.IsThere && disk.CanWrite, free, total, disk.IsThere ? await folders.GetHiddenAsync(ct) : [], list);
        });

        api.MapDelete("/folders", async (FolderSettings folders, MediaDisk disk, IActivityRunner activities, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (disk.IsThere) return Results.Problem("The media folder is available, so it can't be skipped.", statusCode: StatusCodes.Status400BadRequest);
            await folders.ForgetFoundAsync(ct);
            await activities.RecordAsync(new(ActivityKind.Settings, "Continue without the media folder", "Changed on the Settings page", user.UserName()), "Rules for movies and series no longer wait for the media folder. DeveMediaManager can't check what else is in the folder of a title, or whether a download is still using it.");
            return Results.NoContent();
        });

        api.MapPut("/folders/{id:int}", async (int id, IReadOnlyList<FolderChoice> chosen, AppDbContext db, FolderSettings folders, MediaDisk disk, IActivityRunner activities, AutoPauser pauser, ClaimsPrincipal user, CancellationToken ct) =>
        {
            IResult Problem(string message) => Results.Problem(message, statusCode: StatusCodes.Status400BadRequest);
            if (await db.ServiceConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is not { } connection) return Results.NotFound();
            var checkedFolders = new List<PathMap.Folder>();
            foreach (var (service, here) in chosen)
            {
                if (string.IsNullOrWhiteSpace(service) || string.IsNullOrWhiteSpace(here)) return Problem("Enter both folders.");
                var local = Path.TrimEndingDirectorySeparator(Path.GetFullPath(here.Trim()));
                if (!DiskScan.IsIn(local, disk.Root)) return Problem($"{local} is not in the media folder ({disk.Root}).");
                if (!Directory.Exists(local)) return Problem($"The folder {local} does not exist inside the container.");
                checkedFolders.Add(new PathMap.Folder(service.Trim(), local, 0, true));
            }

            if (checkedFolders.Select(folder => folder.Service).Distinct().Count() != checkedFolders.Count) return Problem("Each folder of the service can only be mapped once.");
            await pauser.PauseForFoldersAsync(connection, user.UserName(), ct);
            await folders.SetChosenAsync(id, checkedFolders);
            await activities.RecordAsync(new(ActivityKind.Settings, $"Change the folder mappings of {connection.Name}", "Changed on the Settings page", user.UserName()), checkedFolders.Count == 0 ? "Folders are detected automatically again" : string.Join(", ", checkedFolders.Select(folder => $"{folder.Service} → {folder.Here}")));
            return Results.NoContent();
        });
    }
}
