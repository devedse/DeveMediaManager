using System.Text.Json;
using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Disk;

/// <summary>Where the folders of each service are on this disk: what was found, and what someone entered by hand.</summary>
public sealed class FolderSettings(AppDbContext db)
{
    private const string Found = "FoundFolders:";
    private const string Hidden = "HiddenFolders";

    /// <summary>Set the first time that the files of a service are found. What was found is replaced every time, also when that is nothing.</summary>
    private const string WasThere = "MediaFolderWasThere";

    public async Task<PathMap> FindAsync(int connectionId, DiskScan scan, IEnumerable<PathMap.Sample> known, CancellationToken ct)
    {
        var map = PathMap.Find(scan, known, await GetChosenAsync(connectionId, ct));
        // First, because before there was such a setting it only followed from what this replaces.
        if (map.Folders.Count > 0 || await WasThereAsync(ct)) await db.SetSettingAsync(WasThere, "1");
        await db.SetSettingAsync($"{Found}{connectionId}", JsonSerializer.Serialize(map.Folders.Take(10)));
        return map;
    }

    public Task<IReadOnlyList<PathMap.Folder>> GetFoundAsync(int connectionId, CancellationToken ct) => ReadAsync($"{Found}{connectionId}", ct);
    public Task<bool> WasLookedForAsync(int connectionId, CancellationToken ct) => db.Settings.AnyAsync(s => s.Key == $"{Found}{connectionId}", ct);
    public Task<IReadOnlyList<PathMap.Folder>> GetChosenAsync(int connectionId, CancellationToken ct) => ReadAsync($"Folders:{connectionId}", ct);
    public Task SetChosenAsync(int connectionId, IEnumerable<PathMap.Folder> folders) => db.SetSettingAsync($"Folders:{connectionId}", JsonSerializer.Serialize(folders));

    /// <summary>The folders of the library that couldn't be seen the last time that the app looked.</summary>
    public async Task<IReadOnlyList<HiddenFolder>> GetHiddenAsync(CancellationToken ct) =>
        (await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == Hidden, ct))?.Value is { } json ? JsonSerializer.Deserialize<List<HiddenFolder>>(json) ?? [] : [];

    public Task SetHiddenAsync(IReadOnlyList<HiddenFolder> hidden) => db.SetSettingAsync(Hidden, JsonSerializer.Serialize(hidden.Take(50)));

    /// <summary>Whether the files of a service were ever found in the media folder. Then it has to be there.</summary>
    public Task<bool> WasThereAsync(CancellationToken ct) => db.Settings.AnyAsync(s => s.Key == WasThere || (s.Key.StartsWith(Found) && s.Value != "[]"), ct);

    /// <summary>Whether it isn't there now, while it has to be. Then this app can't see what else would go when something is removed.</summary>
    public async Task<bool> IsMissingAsync(MediaDisk disk, CancellationToken ct) => !disk.IsThere && (disk.IsMounted || await WasThereAsync(ct));

    /// <summary>For who doesn't use the media folder anymore.</summary>
    public Task ForgetFoundAsync(CancellationToken ct) => db.Settings.Where(s => s.Key == WasThere || s.Key.StartsWith(Found)).ExecuteDeleteAsync(ct);

    private async Task<IReadOnlyList<PathMap.Folder>> ReadAsync(string key, CancellationToken ct) =>
        (await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key, ct))?.Value is { } json ? JsonSerializer.Deserialize<List<PathMap.Folder>>(json) ?? [] : [];
}
