using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace DeveMediaManager.FakeServices;

/// <summary>Makes the backup that Maintainerr offers for download: its whole database, with the columns that matter here.</summary>
public static class FakeMaintainerr
{
    public static byte[] CreateBackup(string address, string secret)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE settings (id INTEGER PRIMARY KEY, clientId TEXT, seerr_url TEXT, seerr_api_key TEXT, tautulli_url TEXT, tautulli_api_key TEXT, download_client_type TEXT, download_client_url TEXT, download_client_username TEXT, download_client_password TEXT);
            CREATE TABLE radarr_settings (id INTEGER PRIMARY KEY, serverName TEXT, url TEXT, apiKey TEXT);
            CREATE TABLE sonarr_settings (id INTEGER PRIMARY KEY, serverName TEXT, url TEXT, apiKey TEXT);
            INSERT INTO settings VALUES (1, 'client', $address || '/seerr', $secret, $address || '/tautulli', $secret, 'qbittorrent', $address || '/qbittorrent', $secret, $secret);
            INSERT INTO radarr_settings VALUES (1, 'Radarr', $address || '/radarr', $secret), (2, 'Radarr 4K', 'http://127.0.0.1:1', $secret);
            INSERT INTO sonarr_settings VALUES (1, 'Sonarr', $address || '/sonarr/', $secret);
            """;
        command.Parameters.AddWithValue("$address", address);
        command.Parameters.AddWithValue("$secret", secret);
        command.ExecuteNonQuery();

        var memory = raw.sqlite3_serialize(connection.Handle!, "main", out var size, 0);
        try
        {
            var bytes = new byte[size];
            System.Runtime.InteropServices.Marshal.Copy(memory, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            raw.sqlite3_free(memory);
        }
    }
}
