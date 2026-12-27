using DeveMediaManager.Services;

namespace DeveMediaManager.Downloads;

/// <summary>What is in the download clients right now. Nothing of it is stored, because it changes by the minute.</summary>
public static class DownloadEndpoints
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <param name="Problem">Why this client could not be read. Null when it could.</param>
    public record ClientDto(int Id, string Type, string Name, string? Problem);
    public record DownloadDto(int ClientId, string Id, string Name, long SizeBytes, DownloadState State, string? Source, string? Category, string? Folder, DateTime? AddedAt, DateTime? FinishedAt,
        double? Ratio, long? UploadedBytes, long? SeedingSeconds, int Percent, string? Detail);
    public record DownloadsDto(IReadOnlyList<ClientDto> Clients, IReadOnlyList<DownloadDto> Downloads);

    public static void MapDownloadEndpoints(this RouteGroupBuilder api) => api.MapGet("/downloads", async (ServiceStore services, CancellationToken ct) =>
    {
        var results = await Task.WhenAll((await services.GetAsync<IDownloadSource>(ct)).Select(source => ReadAsync(source, services, ct)));
        return new DownloadsDto(results.Select(r => r.Client).ToList(), results.SelectMany(r => r.Downloads).ToList());
    });

    private static async Task<(ClientDto Client, IEnumerable<DownloadDto> Downloads)> ReadAsync(ConfiguredService<IDownloadSource> source, ServiceStore services, CancellationToken ct)
    {
        var connection = source.Connection;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        string problem;
        try
        {
            var downloads = await source.Integration.GetDownloadsAsync(services.ToEndpoint(connection), timeout.Token);
            return (new ClientDto(connection.Id, connection.Type, connection.Name, null), downloads.Select(d =>
                new DownloadDto(connection.Id, d.ExternalId, d.Name, d.SizeBytes, d.State, d.Source, d.Category, d.Folder, d.AddedAt, d.FinishedAt, d.Ratio, d.UploadedBytes, d.SeedingSeconds, d.Percent, d.Detail)));
        }
        catch (ServiceException ex)
        {
            problem = ex.Message;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            problem = $"Unable to connect to {connection.Name}: the connection timed out.";
        }

        return (new ClientDto(connection.Id, connection.Type, connection.Name, problem), []);
    }
}
