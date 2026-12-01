namespace GalManager.ViewModels;

public enum NotificationSeverity
{
    Warning,
    Error
}

public sealed record BackgroundNotification(string Message, NotificationSeverity Severity)
{
    public bool IsWarning => Severity == NotificationSeverity.Warning;
    public string Level => IsWarning ? "警告" : "错误";
}
