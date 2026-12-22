using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace MapForge.App;

internal static class Pick
{
    public static async Task<string?> Folder(Visual owner, string title, string? current)
    {
        var storage = TopLevel.GetTopLevel(owner)!.StorageProvider;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            SuggestedStartLocation = current is null ? null : await storage.TryGetFolderFromPathAsync(current),
        });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public static async Task<string?> Image(Visual owner, string title)
    {
        var files = await TopLevel.GetTopLevel(owner)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"] }],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
