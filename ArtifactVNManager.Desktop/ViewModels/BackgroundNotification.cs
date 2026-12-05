using System;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;

namespace ArtifactVNManager.ViewModels;

public enum NotificationSeverity
{
    Information,
    Warning,
    Error
}

public sealed record BackgroundNotification(string Message, NotificationSeverity Severity, DateTime Timestamp, bool IsRead = false)
{
    internal int Priority { get; init; }
    internal bool WillTriggerPopUpNotify { get; init; }
    public NotificationRetry? Retry { get; init; }
    public bool HasRetry => Retry is not null;
    public string RetryLabel => Retry?.Label ?? string.Empty;
    public IAsyncRelayCommand? RetryCommand => Retry?.Command;
    public bool IsWarning => Severity == NotificationSeverity.Warning;
    public bool IsInformation => Severity == NotificationSeverity.Information;
    public string Level => Severity switch
    {
        NotificationSeverity.Information => "Info.",
        NotificationSeverity.Warning => "Warn.",
        _ => "Error"
    };
    public string Time => Timestamp.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
}

public sealed record NotificationRetry(string GameId, string Label, IAsyncRelayCommand Command);
