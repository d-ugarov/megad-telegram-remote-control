namespace SmartHome.Core.Notifications;

/// <summary> Settings of the notifications (appsettings); the categories turned down are chosen in the menu. </summary>
public sealed class NotificationSettings
{
    public const string Section = "Notifications";

    /// <summary>
    /// Off by default: every category is sent with sound, as <c>master</c>, whatever was chosen before; the menu has no
    /// page of notifications.
    /// </summary>
    public bool CategoriesEnabled { get; init; }

    /// <summary>
    /// The owner is told when a controller stops answering and when it is back, and about every start of the server. Off by
    /// default: <c>master</c> did not; an outage is in the log in any case.
    /// </summary>
    public bool HealthEnabled { get; init; }
}
