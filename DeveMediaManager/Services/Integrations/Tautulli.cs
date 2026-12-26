using System.Text.Json;
using DeveMediaManager.Data;

namespace DeveMediaManager.Services.Integrations;

public sealed class TautulliIntegration(ServiceHttp http) : IWatchHistorySource
{
    private const int PageSize = 5000;

    public ServiceDefinition Definition { get; } = new("tautulli", "Tautulli", ServiceGroups.WatchHistory,
        "Who watched what, and when.", CredentialKind.ApiKey, "http://192.168.1.10:8181", "Tautulli > Settings > Web Interface > API key");

    public async Task<string> TestAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var info = await CallAsync(service, "get_tautulli_info", "", ct);
        return $"Tautulli {info.Text("tautulli_version")?.TrimStart('v')}";
    }

    public async Task<IReadOnlyList<PlayEntry>> GetPlaysAsync(ServiceEndpoint service, DateTime? since, CancellationToken ct)
    {
        var plays = new List<PlayEntry>();
        var after = since is null ? "" : $"&after={since:yyyy-MM-dd}";
        for (var start = 0; ; start += PageSize)
        {
            // Without grouping, because grouped plays only show the last time someone continued watching.
            var page = await CallAsync(service, "get_history", $"&grouping=0&order_column=date&order_dir=asc&start={start}&length={PageSize}{after}", ct);
            var rows = page.Get("data").Items().ToList();
            plays.AddRange(rows.Select(Parse).OfType<PlayEntry>());
            if (rows.Count < PageSize) return plays;
        }
    }

    internal static PlayEntry? Parse(JsonElement row)
    {
        MediaKind? kind = row.Text("media_type") switch { "movie" => MediaKind.Movie, "episode" => MediaKind.Series, _ => null };
        var watchedAt = row.UnixDate("stopped") ?? row.UnixDate("date");
        // Someone who is watching right now has no row id yet.
        var id = row.Id("row_id") ?? row.Id("id");
        if (kind is null || watchedAt is null || id is null) return null;

        var isEpisode = kind == MediaKind.Series;
        return new PlayEntry(id.Value, kind.Value,
            row.Text(isEpisode ? "grandparent_rating_key" : "rating_key"),
            row.Text(isEpisode ? "grandparent_title" : "title") ?? "Unknown",
            isEpisode ? null : row.Id("year"), // For an episode this is the year of the episode, not of the series.
            isEpisode ? row.Int("parent_media_index") : null,
            isEpisode ? row.Int("media_index") : null,
            isEpisode ? row.Text("title") : null,
            row.Text("friendly_name") ?? row.Text("user") ?? "Unknown",
            row.Text("user"),
            watchedAt.Value, row.Int("play_duration") ?? row.Int("duration") ?? 0, row.Int("percent_complete") ?? 0, row.Number("watched_status") >= 1);
    }

    private async Task<JsonElement> CallAsync(ServiceEndpoint service, string command, string arguments, CancellationToken ct)
    {
        var answer = await http.GetJsonAsync(service, $"/api/v2?apikey={Uri.EscapeDataString(service.ApiKey ?? "")}&cmd={command}{arguments}", ct);
        var response = answer.Get("response") ?? throw ServiceHttp.NotTheService(service);
        if (response.Text("result") != "success") throw new ServiceException($"{service.Name} refused the request: {response.Text("message") ?? "no reason given"}.");
        return response.Get("data") ?? default;
    }
}
