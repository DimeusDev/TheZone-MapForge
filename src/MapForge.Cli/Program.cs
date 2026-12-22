using MapForge.Core;

Console.OutputEncoding = System.Text.Encoding.UTF8;

return args switch
{
    [] => List(),
    ["convert", var id, .. var rest] => Convert(id, rest),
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
    UncrashedLibrary.WorkshopMaps().Concat(UncrashedLibrary.FindPaks() is { } paks ? UncrashedLibrary.OfficialMaps(paks) : []);

int Convert(string id, string[] rest)
{
    var map = AllMaps().FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    var paks = UncrashedLibrary.FindPaks();
    var destination = rest.FirstOrDefault(a => !a.StartsWith("--")) ?? ZoneLibrary.FindCustomMaps();
    if (map is null || paks is null || destination is null)
    {
        Console.Error.WriteLine(map is null ? $"No map with id {id}." : paks is null ? "Uncrashed not found." : "The Zone not found.");
        return 1;
    }

    var quality = rest.Contains("--low") ? Quality.Low : rest.Contains("--high") ? Quality.High : Quality.Medium;
    var options = new ConversionOptions(quality, !rest.Contains("--no-decals"), !rest.Contains("--no-scenery"), !rest.Contains("--no-vegetation"), !rest.Contains("--fly-through"));
    var result = UncrashedConverter.Convert(map, paks, destination, options, new ConsoleProgress());
    Console.WriteLine($"{result.Folder}{(result.MissingItems > 0 ? $"  ({result.MissingItems} items missing)" : "")}");
    return 0;
}

int Usage()
{
    Console.Error.WriteLine("mapforge\nmapforge convert <id> [folder] [--low|--high] [--no-decals] [--no-scenery] [--no-vegetation] [--fly-through]");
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
