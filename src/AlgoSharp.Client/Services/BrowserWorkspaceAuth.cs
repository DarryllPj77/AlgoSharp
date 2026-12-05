using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace AlgoSharp.Web.Services;

/// <summary>
/// The static app has no accounts yet (Neon Auth comes in phase 4). Everything Solve It does here happens on the
/// visitor's own device: code compiles and runs in the browser and drafts stay in this browser's IndexedDB. So the
/// workspace is open, and it belongs to this browser: one local owner, "browser", whose library is
/// IndexedDB "algosharp-u-browser". No server ever sees this identity.
/// </summary>
public sealed class BrowserWorkspaceAuth : AuthenticationStateProvider
{
    private static readonly Task<AuthenticationState> State = Task.FromResult(new AuthenticationState(new ClaimsPrincipal(
        new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "browser"), new Claim(ClaimTypes.Name, "This browser")], "browser"))));

    public override Task<AuthenticationState> GetAuthenticationStateAsync() => State;
}
