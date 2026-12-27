using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Library;

/// <summary>
/// The libraries of a media server, and which of them this app doesn't have to look at. What is in those is on no page and no
/// rule finds it. Their titles are still read, because the files of those are in use like any other.
/// </summary>
public sealed class ServerLibraries(AppDbContext db, ServiceStore services, AutoPauser pauser, IActivityRunner activities, SyncWorker sync)
{
    /// <param name="Titles">Null when it isn't known yet, because there was no sync since this app keeps track of it.</param>
    public sealed record LibraryDto(string Id, string Name, MediaKind Kind, bool IsLeftOut, int? Titles, long SizeBytes);

    /// <returns>Null when there is no such media server.</returns>
    /// <exception cref="ServiceException">When it can't be reached.</exception>
    public async Task<IReadOnlyList<LibraryDto>?> GetAsync(int connectionId, CancellationToken ct)
    {
        if (await FindAsync(connectionId, ct) is not { } server) return null;
        var libraries = await server.Integration.GetLibrariesAsync(services.ToEndpoint(server.Connection), ct);
        var titles = (await db.AllMediaItems.AsNoTracking().Select(m => new { m.LibraryIds, m.SizeBytes }).ToListAsync(ct)).SelectMany(m => m.LibraryIds.Select(id => (Id: id, m.SizeBytes))).ToLookup(title => title.Id, title => title.SizeBytes);
        return libraries.Select(library => new LibraryDto(library.Id, library.Name, library.Kind, server.Connection.LeftOutLibraries.Contains(library.Id), titles.Count == 0 ? null : titles[library.Id].Count(), titles[library.Id].Sum())).ToList();
    }

    /// <returns>Why it can't be saved. Null when it was.</returns>
    /// <exception cref="ServiceException">When the media server can't be reached. Then it isn't known which libraries it has.</exception>
    public async Task<string?> LeaveOutAsync(int connectionId, IReadOnlyCollection<string> ids, string user, CancellationToken ct)
    {
        if (await FindAsync(connectionId, ct) is not { } server) return "This media server is no longer connected.";
        var libraries = await server.Integration.GetLibrariesAsync(services.ToEndpoint(server.Connection), ct);
        if (ids.Any(id => libraries.All(library => library.Id != id))) return $"The libraries of {server.Connection.Name} have changed. Review the updated list and try again.";

        var before = libraries.Where(library => server.Connection.LeftOutLibraries.Contains(library.Id)).ToList();
        var now = libraries.Where(library => ids.Contains(library.Id)).ToList();
        if (before.SequenceEqual(now)) return null;
        // Before it is saved, because from then on something automatic can use it.
        await pauser.PauseForLibrariesAsync(server.Connection, user, ct);
        var connection = await db.ServiceConnections.FirstAsync(c => c.Id == connectionId, ct);
        connection.LeftOutLibraries = now.Select(library => library.Id).ToList();
        await db.SaveChangesAsync(CancellationToken.None);
        await MarkAsync(db, CancellationToken.None);

        var changes = new[] { (Text: "Excluded:", Libraries: now.Except(before)), (Text: "Included again:", Libraries: before.Except(now)) }.Where(change => change.Libraries.Any())
            .Select(change => $"{change.Text} {string.Join(", ", change.Libraries.Select(library => library.Name))}.");
        await activities.RecordAsync(new(ActivityKind.Settings, $"Change the libraries of {connection.Name}", "Changed on the Services page", user), string.Join(" ", changes));
        sync.Request($"The included libraries of {connection.Name} were changed", user);
        return null;
    }

    internal static async Task<HashSet<string>> GetLeftOutAsync(AppDbContext db, CancellationToken ct) =>
        (await db.ServiceConnections.AsNoTracking().Select(c => c.LeftOutLibraries).ToListAsync(ct)).SelectMany(ids => ids).ToHashSet();

    /// <summary>
    /// Works out which titles are left out. One that is in another library as well is not, because someone wants to see that
    /// library.
    /// </summary>
    internal static async Task MarkAsync(AppDbContext db, CancellationToken ct)
    {
        var leftOut = await GetLeftOutAsync(db, ct);
        var changed = (await db.AllMediaItems.AsNoTracking().Select(m => new { m.Id, m.LibraryIds, m.IsLeftOut }).ToListAsync(ct))
            .Select(m => (m.Id, m.IsLeftOut, ShouldBe: m.LibraryIds.Count > 0 && m.LibraryIds.All(leftOut.Contains))).Where(m => m.IsLeftOut != m.ShouldBe).ToList();
        foreach (var group in changed.GroupBy(m => m.ShouldBe))
            foreach (var ids in group.Select(m => m.Id).Chunk(500)) await db.AllMediaItems.Where(m => ids.Contains(m.Id)).ExecuteUpdateAsync(set => set.SetProperty(m => m.IsLeftOut, group.Key), ct);
    }

    private async Task<ConfiguredService<IMediaServer>?> FindAsync(int connectionId, CancellationToken ct) => (await services.GetAsync<IMediaServer>(ct)).FirstOrDefault(server => server.Connection.Id == connectionId);
}
