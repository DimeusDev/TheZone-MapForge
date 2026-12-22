using System.Text.Json;
using System.Text.RegularExpressions;

namespace MapForge.Core;

public enum WorkshopSort { Popular, MostSubscribed, TopRated, Newest, Updated }

/// <param name="Content">Steam's id for the current version of the files.</param>
public sealed record WorkshopItem(string Id, string Title, string Author, string Description, int Subscribers, long Size, string? Picture, ulong Content)
{
    public string Page => $"https://steamcommunity.com/sharedfiles/filedetails/?id={Id}";
}

public sealed record WorkshopPage(IReadOnlyList<WorkshopItem> Items, int Total, bool HasMore);

/// <summary>Uncrashed's maps on the Steam Workshop. Steam's search API needs a key, so this reads the public pages.</summary>
public static partial class Workshop
{
    private const string PageData = "id=\"valve-ssr-data\"";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <param name="search">Words, or the link or id of one map.</param>
    /// <param name="page">Starts at 1.</param>
    public static async Task<WorkshopPage> Browse(string search, WorkshopSort sort, int page, CancellationToken cancel = default)
    {
        search = search.Trim();
        if (ItemId().Match(search) is { Success: true } link)
        {
            var item = await Find(link.Groups[1].Value, cancel);
            return new WorkshopPage(item is null ? [] : [item], item is null ? 0 : 1, false);
        }

        var order = sort switch
        {
            WorkshopSort.MostSubscribed => "totaluniquesubscribers",
            WorkshopSort.TopRated => "toprated",
            WorkshopSort.Newest => "mostrecent",
            WorkshopSort.Updated => "lastupdated",
            _ => search.Length > 0 ? "textsearch" : "trend",
        };
        var html = await Http.GetStringAsync(
            $"https://steamcommunity.com/workshop/browse/?appid={UncrashedLibrary.AppId}&section=readytouseitems&requiredtags%5B0%5D=Environment"
            + $"&browsesort={order}&days=7&searchtext={Uri.EscapeDataString(search)}&p={page}&l=english", cancel);
        return Parse(html);
    }

    /// <summary>One map by its id, or null if there is none.</summary>
    public static async Task<WorkshopItem?> Find(string id, CancellationToken cancel = default)
    {
        using var form = new FormUrlEncodedContent([new("itemcount", "1"), new("publishedfileids[0]", id)]);
        using var response = await Http.PostAsync("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", form, cancel);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
        var item = json.RootElement.GetProperty("response").GetProperty("publishedfiledetails")[0];
        return item.GetProperty("result").GetInt32() == 1 && item.GetProperty("consumer_app_id").GetInt32() == UncrashedLibrary.AppId
            ? Read(item, "", "description")
            : null;
    }

    public static async Task<byte[]?> Picture(WorkshopItem item) =>
        string.IsNullOrEmpty(item.Picture) ? null : await Http.GetByteArrayAsync($"{item.Picture}?imw=480&imh=270&ima=fit&impolicy=Letterbox");

    private static WorkshopPage Parse(string html)
    {
        using var queries = PageQueries(html);
        var authors = new Dictionary<string, string>();
        JsonElement? found = null;
        foreach (var query in queries.RootElement.GetProperty("queries").EnumerateArray())
        {
            var data = query.GetProperty("state").GetProperty("data");
            switch (query.GetProperty("queryKey")[0].GetString())
            {
                case "workshop_browse":
                    found = data;
                    break;
                case "PlayerLinkDetails" when data.ValueKind == JsonValueKind.Object && data.TryGetProperty("public_data", out var player):
                    authors[Text(player, "steamid")] = Text(player, "persona_name");
                    break;
            }
        }
        if (found is not { ValueKind: JsonValueKind.Object } results || !results.TryGetProperty("results", out var items))
            throw Changed();

        return new WorkshopPage(
            items.EnumerateArray().Select(i => Read(i, authors.GetValueOrDefault(Text(i, "creator"), ""), "short_description")).ToList(),
            results.GetProperty("total_count").GetInt32(),
            results.GetProperty("current_page").GetInt32() < results.GetProperty("total_pages").GetInt32());
    }

    // The page carries its data as JSON inside a JSON string.
    private static JsonDocument PageQueries(string html)
    {
        try
        {
            var start = html.IndexOf(PageData, StringComparison.Ordinal);
            if (start < 0)
                throw Changed();
            start = html.IndexOf('>', start) + 1;
            using var page = JsonDocument.Parse(html.AsMemory(start, html.IndexOf("</script>", start, StringComparison.Ordinal) - start));
            return JsonDocument.Parse(page.RootElement.GetProperty("renderContext").GetProperty("queryData").GetString()!);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException)
        {
            throw Changed();
        }
    }

    private static InvalidDataException Changed() => new("Steam changed its Workshop pages. MapForge needs an update.");

    private static WorkshopItem Read(JsonElement item, string author, string description) => new(
        Text(item, "publishedfileid"),
        Text(item, "title").Trim(),
        author,
        Text(item, description).Trim(),
        item.TryGetProperty("subscriptions", out var subscribers) ? subscribers.GetInt32() : 0,
        long.TryParse(Text(item, "file_size"), out var size) ? size : 0,
        Text(item, "preview_url"),
        ulong.TryParse(Text(item, "hcontent_file"), out var content) ? content : 0);

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? value.ToString() : "";

    [GeneratedRegex(@"^(?:https?://steamcommunity\.com/\S*[?&]id=)?(\d{8,})\b")]
    private static partial Regex ItemId();
}
