using System;
using System.Globalization;

namespace ArtifactVNManager.ViewModels;

public enum NotificationSeverity
{
    Information,
    Warning,
    Error
}

public sealed record BackgroundNotification(string Message, NotificationSeverity Severity, DateTime Timestamp, bool IsRead = false)
{
    public bool IsWarning => Severity == NotificationSeverity.Warning;
    public bool IsInformation => Severity == NotificationSeverity.Information;
    public string Level => Severity switch
    {
        NotificationSeverity.Information => "通知",
        NotificationSeverity.Warning => "警告",
        _ => "错误"
    };
    public string Time => Timestamp.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
}
