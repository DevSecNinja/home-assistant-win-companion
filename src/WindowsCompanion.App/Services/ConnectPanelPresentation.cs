namespace WindowsCompanion_App.Services;

/// <summary>
/// What the Connect panel offers. When Home Assistant only needs a new sign-in for a
/// registration this PC still holds, it says so and prefills the saved server, so
/// signing in again is clearly safe and keeps the existing device.
/// </summary>
internal sealed record ConnectPanelPresentation(string SignInLabel, string? Notice, string? PrefillUrl)
{
    internal const string SignInAgainNotice =
        "Home Assistant needs you to sign in again. This PC's existing device registration will be kept.";

    internal static ConnectPanelPresentation Create(string? signInAgainUrl) =>
        string.IsNullOrWhiteSpace(signInAgainUrl)
            ? new("Sign in", null, null)
            : new("Sign in again", SignInAgainNotice, signInAgainUrl.TrimEnd('/'));
}
