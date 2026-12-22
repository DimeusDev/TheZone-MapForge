using System.Diagnostics;
using MapForge.Core;

namespace MapForge.App;

/// <summary>A map that is ready to be read. One that was downloaded is deleted again when this is disposed.</summary>
public sealed class MapFiles(UncrashedMap map, string? download = null) : IDisposable
{
    private const string Prefix = "MapForge-";
    private static readonly string Downloads = Path.Combine(Path.GetTempPath(), $"{Prefix}{Environment.ProcessId}");

    public UncrashedMap Map => map;

    public static async Task<MapFiles> Download(WorkshopItem item, IProgress<ConversionProgress> progress, CancellationToken cancel)
    {
        var folder = Path.Combine(Downloads, Guid.NewGuid().ToString("N"));
        return new MapFiles(await WorkshopDownload.Get(item, folder, progress, cancel), folder);
    }

    public void Dispose()
    {
        if (download is not null)
            Delete(download);
    }

    public static void DeleteDownloads() => Delete(Downloads);

    /// <summary>Removes what a crash left behind.</summary>
    public static void DeleteOldDownloads()
    {
        var running = Process.GetProcesses().Select(p => p.Id).ToHashSet();
        foreach (var folder in Directory.EnumerateDirectories(Path.GetTempPath(), $"{Prefix}*"))
            if (int.TryParse(Path.GetFileName(folder)[Prefix.Length..], out var process) && !running.Contains(process))
                Delete(folder);
    }

    private static void Delete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Still in use. The next start removes it.
        }
    }
}
