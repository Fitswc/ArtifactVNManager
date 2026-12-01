using System;
using System.Globalization;

namespace GalManager.ViewModels;

public enum NotificationSeverity
{
    Warning,
    Error
}

public sealed record BackgroundNotification(string Message, NotificationSeverity Severity, DateTime Timestamp)
{
    public bool IsWarning => Severity == NotificationSeverity.Warning;
    public string Level => IsWarning ? "警告" : "错误";
    public string Time => Timestamp.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
}
