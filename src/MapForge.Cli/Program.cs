using MapForge.Core;

Console.OutputEncoding = System.Text.Encoding.UTF8;

return args switch
{
    [] => List(),
    ["search", .. var words] => await Search(string.Join(' ', words)),
    ["convert", var id, .. var rest] => await Convert(id, rest),
    _ => Usage(),
};

int List()
{
    Console.WriteLine($"Uncrashed: {UncrashedLibrary.FindPaks() ?? "not found"}");
    foreach (var map in AllMaps())
        Console.WriteLine($"  {map.Id}  {map.Title}  [{map.BaseLevel}]");

    Console.WriteLine($"The Zone: {ZoneLibrary.FindCustomMaps() ?? "not found"}");
    return 0;
}

IEnumerable<UncrashedMap> AllMaps() =>
    UncrashedLibrary.SubscribedMaps().Concat(UncrashedLibrary.FindPaks() is { } paks ? UncrashedLibrary.OfficialMaps(paks) : []);

async Task<int> Search(string words)
{
    foreach (var item in (await Workshop.Browse(words, WorkshopSort.Popular, 1)).Items)
        Console.WriteLine($"  {item.Id}  {item.Title}  ({item.Author})");
    return 0;
}

async Task<int> Convert(string id, string[] rest)
{
    var paks = UncrashedLibrary.FindPaks();
    var destination = rest.FirstOrDefault(a => !a.StartsWith("--")) ?? ZoneLibrary.FindCustomMaps();
    if (paks is null || destination is null)
    {
        Console.Error.WriteLine(paks is null ? "Uncrashed not found." : "The Zone not found.");
        return 1;
    }

    var quality = rest.Contains("--low") ? Quality.Low : rest.Contains("--high") ? Quality.High : Quality.Medium;
    var options = new ConversionOptions(quality, !rest.Contains("--no-decals"), !rest.Contains("--no-scenery"), !rest.Contains("--no-vegetation"), !rest.Contains("--fly-through"), rest.Contains("--gates"));
    var progress = new ConsoleProgress();
    var map = AllMaps().FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    var download = Path.Combine(Path.GetTempPath(), $"MapForge-{Environment.ProcessId}");
    try
    {
        if (map is null && id.All(char.IsAsciiDigit) && await Workshop.Find(id) is { } item)
            map = await WorkshopDownload.Get(item, download, progress);
        if (map is null)
        {
            Console.Error.WriteLine($"No map with id {id}.");
            return 1;
        }
        var result = UncrashedConverter.Convert(map, paks, destination, options, progress);
        Console.WriteLine($"{result.Folder}{(result.MissingItems > 0 ? $"  ({result.MissingItems} items missing)" : "")}");
        return 0;
    }
    finally
    {
        if (Directory.Exists(download))
            Directory.Delete(download, recursive: true);
    }
}

int Usage()
{
    Console.Error.WriteLine("mapforge\nmapforge search <words>\nmapforge convert <id> [folder] [--low|--high] [--no-decals] [--no-scenery] [--no-vegetation] [--fly-through] [--gates]");
    return 1;
}

internal sealed class ConsoleProgress : IProgress<ConversionProgress>
{
    private string? _stage;

    public void Report(ConversionProgress value)
    {
        if (value.Stage != _stage)
            Console.WriteLine($"{value.Fraction,4:0%}  {_stage = value.Stage}");
    }
}
