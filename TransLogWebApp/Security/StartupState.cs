namespace TransLogWebApp.Security;

/// <summary>What went wrong while the app started (database step), so it can be shown while we fix things.</summary>
public static class StartupState
{
    public static string? Error { get; set; }
}
