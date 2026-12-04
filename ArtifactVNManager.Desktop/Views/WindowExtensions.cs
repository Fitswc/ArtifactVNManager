using System;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace ArtifactVNManager.Views;

internal static class WindowExtensions
{
    internal static async Task ShowUntilClosedAsync(this Window window, Window? owner = null)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClosed(object? sender, EventArgs e) => closed.TrySetResult();

        window.Closed += OnClosed;
        try
        {
            if (owner is null)
                window.Show();
            else
                window.Show(owner);
            await closed.Task;
        }
        finally
        {
            window.Closed -= OnClosed;
        }
    }
}
