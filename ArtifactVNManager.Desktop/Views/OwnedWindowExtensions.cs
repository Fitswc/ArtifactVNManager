using System;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace ArtifactVNManager.Views;

internal static class OwnedWindowExtensions
{
    internal static async Task ShowOwnedAsync(this Window window, Window owner)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClosed(object? sender, EventArgs e) => closed.TrySetResult();

        window.Closed += OnClosed;
        try
        {
            window.Show(owner);
            await closed.Task;
        }
        finally
        {
            window.Closed -= OnClosed;
        }
    }
}
