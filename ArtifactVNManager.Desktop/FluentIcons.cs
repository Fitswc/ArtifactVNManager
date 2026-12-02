using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace ArtifactVNManager;

// The app bundles Fluent UI System Icons geometry independently of its control theme.
public static class FluentIcons
{
    public static FuncValueConverter<string, Geometry?> FromKey { get; } =
        new(key => key is null ? null : Resolve(key));

    internal static Geometry Resolve(string key) =>
        Application.Current?.FindResource(key) as Geometry
        ?? throw new InvalidOperationException($"找不到 Fluent 图标资源: {key}");
}
