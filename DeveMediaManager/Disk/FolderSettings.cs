using System.Text.Json;
using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Disk;

/// <summary>Where the folders of each service are on this disk: what was found, and what someone entered by hand.</summary>
public sealed class FolderSettings(AppDbContext db)
{
    private const string Found = "FoundFolders:";

    public async Task<PathMap> FindAsync(int connectionId, DiskScan scan, IEnumerable<PathMap.Sample> known, CancellationToken ct)
    {
        var map = PathMap.Find(scan, known, await GetChosenAsync(connectionId, ct));
        await db.SetSettingAsync($"{Found}{connectionId}", JsonSerializer.Serialize(map.Folders.Take(10)));
        return map;
    }

    public Task<IReadOnlyList<PathMap.Folder>> GetFoundAsync(int connectionId, CancellationToken ct) => ReadAsync($"{Found}{connectionId}", ct);
    public Task<IReadOnlyList<PathMap.Folder>> GetChosenAsync(int connectionId, CancellationToken ct) => ReadAsync($"Folders:{connectionId}", ct);
    public Task SetChosenAsync(int connectionId, IEnumerable<PathMap.Folder> folders) => db.SetSettingAsync($"Folders:{connectionId}", JsonSerializer.Serialize(folders));

    /// <summary>Whether the files of a service were ever found in the media folder. Then it has to be there.</summary>
    public Task<bool> WasThereAsync(CancellationToken ct) => db.Settings.AnyAsync(s => s.Key.StartsWith(Found) && s.Value != "[]", ct);

    /// <summary>For who doesn't use the media folder anymore.</summary>
    public Task ForgetFoundAsync(CancellationToken ct) => db.Settings.Where(s => s.Key.StartsWith(Found)).ExecuteDeleteAsync(ct);

    private async Task<IReadOnlyList<PathMap.Folder>> ReadAsync(string key, CancellationToken ct) =>
        (await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key, ct))?.Value is { } json ? JsonSerializer.Deserialize<List<PathMap.Folder>>(json) ?? [] : [];
}
