using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;

namespace ArtifactVNManager.Views;

internal static class LocalPathPicker
{
    internal static async Task<string?> PickLocalFileAsync(this IStorageProvider storage, string title,
        IReadOnlyList<FilePickerFileType> fileTypes)
    {
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = fileTypes });
        return FirstLocalPath(files, "请选择本地文件。");
    }

    internal static async Task<string?> PickLocalDirectoryAsync(this IStorageProvider storage, string title)
    {
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return FirstLocalPath(folders, "请选择本地目录。");
    }

    // 取消选择时返回空。已选项无法解析为本地路径时，由调用窗口显示错误。
    private static string? FirstLocalPath(IReadOnlyList<IStorageItem> items, string error) =>
        items.Count == 0 ? null : items[0].TryGetLocalPath() ?? throw new ArgumentException(error);
}
