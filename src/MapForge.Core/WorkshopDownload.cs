using SteamKit2;
using SteamKit2.CDN;

namespace MapForge.Core;

/// <summary>Downloads Workshop files the way steamcmd does, with an anonymous login.</summary>
public static class WorkshopDownload
{
    private const uint App = UncrashedLibrary.AppId;
    private const int Attempts = 5;

    /// <summary>Downloads a map into <paramref name="folder"/>, which must not exist yet and is removed again on failure.</summary>
    public static async Task<UncrashedMap> Get(WorkshopItem item, string folder, IProgress<ConversionProgress>? progress = null, CancellationToken cancel = default)
    {
        if (item.Content == 0)
            throw new InvalidDataException("Steam has no files for this map.");

        progress?.Report(new("Connecting to Steam", 0));
        Directory.CreateDirectory(folder);
        try
        {
            var client = new SteamClient();
            try
            {
                await LogOn(client, cancel);
                await Fetch(client, item.Content, folder, p => progress?.Report(new("Downloading the map", p)), cancel);
            }
            finally
            {
                client.Disconnect();
            }
            return UncrashedLibrary.ReadItem(folder) ?? throw new InvalidDataException("This Workshop item isn't a map.");
        }
        catch (Exception e)
        {
            Directory.Delete(folder, recursive: true);
            if (e is AsyncJobFailedException or TaskCanceledException && !cancel.IsCancellationRequested)
                throw new IOException("Steam didn't answer. Try again later.", e);
            throw;
        }
    }

    private static async Task LogOn(SteamClient client, CancellationToken cancel)
    {
        var callbacks = new CallbackManager(client);
        EResult? result = null;
        using var connected = callbacks.Subscribe<SteamClient.ConnectedCallback>(_ => client.GetHandler<SteamUser>()!.LogOnAnonymous());
        using var disconnected = callbacks.Subscribe<SteamClient.DisconnectedCallback>(_ => result ??= EResult.NoConnection);
        using var loggedOn = callbacks.Subscribe<SteamUser.LoggedOnCallback>(c => result = c.Result);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        client.Connect();
        while (result is null)
            await callbacks.RunWaitCallbackAsync(timeout.Token);
        if (result != EResult.OK)
            throw new IOException($"Steam can't be reached ({result}).");
    }

    private static async Task Fetch(SteamClient client, ulong content, string folder, Action<double> progress, CancellationToken cancel)
    {
        var steam = client.GetHandler<SteamContent>()!;
        var key = await client.GetHandler<SteamApps>()!.GetDepotDecryptionKey(App, App).ToTask().WaitAsync(cancel);
        if (key.Result != EResult.OK)
            throw new IOException($"Steam refused the download ({key.Result}).");
        var code = await steam.GetManifestRequestCode(App, App, content).WaitAsync(cancel);
        var servers = (await steam.GetServersForSteamPipe().WaitAsync(cancel))
            .Where(s => s.Type is "SteamCache" or "CDN" && s.AllowedAppIds.Length == 0)
            .ToList();
        if (servers.Count == 0)
            throw new IOException("Steam has no download server available.");

        using var cdn = new Client(client);
        var manifest = await Try(server => cdn.DownloadManifestAsync(App, content, code, server, key.DepotKey));
        var files = (manifest.Files ?? []).Where(f => !f.Flags.HasFlag(EDepotFileFlag.Directory)).ToList();
        foreach (var file in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf(file))!);
            using var created = File.Create(PathOf(file));
            created.SetLength((long)file.TotalSize);
        }

        var total = Math.Max(1, files.Sum(f => (double)f.TotalSize));
        var (done, turn) = (0L, new Lock());
        await Parallel.ForEachAsync(
            files.SelectMany(file => file.Chunks.Select(chunk => (file, chunk))),
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancel },
            async (part, _) =>
            {
                var buffer = new byte[part.chunk.UncompressedLength];
                var size = await Try(server => cdn.DownloadDepotChunkAsync(App, part.chunk, server, buffer, key.DepotKey));
                using var target = File.OpenHandle(PathOf(part.file), FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                RandomAccess.Write(target, buffer.AsSpan(0, size), (long)part.chunk.Offset);
                lock (turn)
                    progress((done += size) / total);
            });

        string PathOf(DepotManifest.FileData file)
        {
            var path = Path.GetFullPath(Path.Combine(folder, file.FileName));
            return path.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? path
                : throw new InvalidDataException("This Workshop item has unsafe file names.");
        }

        async Task<T> Try<T>(Func<Server, Task<T>> download)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return await download(servers[attempt % servers.Count]).WaitAsync(cancel);
                }
                catch (Exception e) when (attempt < Attempts - 1 && !cancel.IsCancellationRequested
                                          && e is HttpRequestException or SteamKitWebRequestException or IOException or InvalidDataException or TaskCanceledException)
                {
                    await Task.Delay(300 * (attempt + 1), cancel);
                }
            }
        }
    }
}
