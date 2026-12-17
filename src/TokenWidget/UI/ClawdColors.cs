namespace TokenWidget.UI;

/// Clawd's color for each account, so two Clawds on the taskbar (one per account) tell apart, and one
/// Clawd shows whose numbers are on screen. The default account keeps his own coral; the others get a
/// blue, a green, then a purple, until a color is picked in Settings > Accounts (AccountPrefs.MascotColor).
internal static class ClawdColors
{
    public static readonly uint[] Others = [0x4A8FE7, 0x3FB97A, 0xA06CE0];

    /// The picked color, or the account's default. Null: Clawd's own coral.
    public static uint? Of(AppModel model, AccountUsage account) =>
        Picked(account.Account.Id) is { } picked ? picked : Default(model, account);

    /// The color the account gets without a pick: its place among the accounts.
    public static uint? Default(AppModel model, AccountUsage account)
    {
        if (account.Account.IsDefault) return null;
        var place = model.Accounts.Where(a => !a.Account.IsDefault).ToList().IndexOf(account);
        return Others[Math.Max(0, place) % Others.Length];
    }

    public static uint? Picked(string id) =>
        UsageColors.Parse(Prefs.Current.Accounts?.FirstOrDefault(p => p.Id == id)?.MascotColor);

    /// What Clawd looks like with no color at all, for the color button: a mid coral.
    public const uint Coral = 0xD97757;
}
