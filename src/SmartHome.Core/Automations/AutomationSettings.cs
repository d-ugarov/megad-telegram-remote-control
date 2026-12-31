namespace SmartHome.Core.Automations;

/// <summary> Settings of automations (appsettings); the automations themselves are in the house files. </summary>
public sealed class AutomationSettings
{
    public const string Section = "Automation";

    /// <summary> Off by default: the house behaves as <c>master</c>, automations are turned on in the house when ready. </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Automations that run at times of day; off by default, turned on in the house when the schedules of the controllers
    /// are to be moved to the server. Needs <see cref="Enabled"/>.
    /// </summary>
    public bool SchedulesEnabled { get; init; }
}
