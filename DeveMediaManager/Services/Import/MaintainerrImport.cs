using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace DeveMediaManager.Services.Import;

/// <summary>Services that were found and wait for the user to confirm them. The keys stay in here.</summary>
public sealed class PendingImports(TimeProvider time)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, IReadOnlyList<ConnectionInput> Services)> _imports = [];

    public Guid Add(IReadOnlyList<ConnectionInput> services)
    {
        foreach (var old in _imports.Where(import => time.GetUtcNow() - import.Value.At > Lifetime)) _imports.TryRemove(old.Key, out _);
        var id = Guid.NewGuid();
        _imports[id] = (time.GetUtcNow(), services);
        return id;
    }

    public IReadOnlyList<ConnectionInput>? Find(Guid id) => _imports.TryGetValue(id, out var import) && time.GetUtcNow() - import.At <= Lifetime ? import.Services : null;

    public void Remove(Guid id) => _imports.TryRemove(id, out _);
}

/// <summary>Reads which services are set up in Maintainerr from its database. Plex is left out: this app has its own sign-in for that.</summary>
public static class MaintainerrImport
{
    /// <exception cref="InvalidDataException">When it isn't a database of Maintainerr.</exception>
    public static IReadOnlyList<ConnectionInput> Read(byte[] database)
    {
        if (database.Length < 512 || !database.AsSpan().StartsWith("SQLite format 3\0"u8)) throw new InvalidDataException("This isn't a database. In Maintainerr, go to Settings → General → Backup Database, and use the file you get there.");
        // A copy of a running database says that there is a second file next to it. There isn't, and it can do without.
        database[18] = database[19] = 1;

        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        try
        {
            Load(connection, database);
            var settings = ReadRows(connection, "settings").FirstOrDefault() ?? throw new InvalidDataException("This is a database, but not one of Maintainerr.");
            var found = new List<ConnectionInput?>
            {
                // It had other names in older versions.
                WithKey("seerr", null, settings.Text("seerr_url") ?? settings.Text("jellyseerr_url") ?? settings.Text("overseerr_url"), settings.Text("seerr_api_key") ?? settings.Text("jellyseerr_api_key") ?? settings.Text("overseerr_api_key"))
            };
            found.AddRange(ReadRows(connection, "radarr_settings").Select(server => WithKey("radarr", server.Text("serverName"), server.Text("url"), server.Text("apiKey"))));
            found.AddRange(ReadRows(connection, "sonarr_settings").Select(server => WithKey("sonarr", server.Text("serverName"), server.Text("url"), server.Text("apiKey"))));
            found.Add(WithKey("tautulli", null, settings.Text("tautulli_url"), settings.Text("tautulli_api_key")));
            found.Add(DownloadClient(settings));
            return found.OfType<ConnectionInput>().ToList();
        }
        catch (SqliteException ex)
        {
            throw new InvalidDataException("This database is damaged or not complete.", ex);
        }
    }

    private static ConnectionInput? WithKey(string type, string? name, string? url, string? key) => url is null || key is null ? null : new ConnectionInput(type, name, url, key);

    private static ConnectionInput? DownloadClient(Dictionary<string, string?> settings)
    {
        if (settings.Text("download_client_type") != "qbittorrent" || settings.Text("download_client_url") is not { } url) return null;
        var (username, password) = (settings.Text("download_client_username"), settings.Text("download_client_password"));
        // Maintainerr accepts an API key as the password, without a username.
        return username is null && password?.StartsWith("qbt_", StringComparison.Ordinal) == true
            ? new ConnectionInput("qbittorrent", null, url, password)
            : new ConnectionInput("qbittorrent", null, url, Username: username, Password: password);
    }

    /// <summary>Opens the database from memory, so the keys in it are never written to the disk.</summary>
    private static void Load(SqliteConnection connection, byte[] database)
    {
        var memory = raw.sqlite3_malloc64(database.Length);
        if (memory == IntPtr.Zero) throw new InvalidDataException("This database is too big.");
        Marshal.Copy(database, 0, memory, database.Length);
        // SQLite cleans up the memory, also when this fails.
        SqliteException.ThrowExceptionForRC(raw.sqlite3_deserialize(connection.Handle, "main", memory, database.Length, database.Length, raw.SQLITE_DESERIALIZE_FREEONCLOSE | raw.SQLITE_DESERIALIZE_READONLY), connection.Handle);
    }

    private static List<Dictionary<string, string?>> ReadRows(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        // Only a real table: a file from someone else could contain a view that does something else.
        command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'table' AND name = $table";
        command.Parameters.AddWithValue("$table", table);
        if ((long)command.ExecuteScalar()! == 0) return [];

        command.CommandText = $"SELECT * FROM {table} ORDER BY id";
        using var reader = command.ExecuteReader();
        var rows = new List<Dictionary<string, string?>>();
        while (reader.Read()) rows.Add(Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName, i => reader.IsDBNull(i) ? null : reader.GetValue(i).ToString(), StringComparer.OrdinalIgnoreCase));
        return rows;
    }

    private static string? Text(this Dictionary<string, string?> row, string column) => row.GetValueOrDefault(column) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
