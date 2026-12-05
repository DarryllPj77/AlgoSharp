namespace AlgoSharp.Accounts;

/// <summary>
/// The static app's stand-in for the server's AccountsStatus (shared pages such as My Problems ask it whether accounts
/// exist). Here they always do: Neon Auth runs in the browser.
/// </summary>
public sealed class AccountsStatus
{
    public bool Enabled => true;
}
