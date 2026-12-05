using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;

namespace AlgoSharp.Web.Services;

public sealed record AuthUser(string Id, string Email, string Name)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Email : Name;
}

public sealed record AuthResult<T>(bool Ok, T? Value, string? Error);

/// <summary>
/// Accounts in the static app: Neon Managed Better Auth (the "migration" branch until cutover), through
/// wwwroot js/neon-auth.js (bundled from auth-js/neon-auth.mjs). The session lives with the SDK in the browser;
/// this class only asks it questions and turns the answers into an <see cref="AuthenticationState"/>.
/// </summary>
public sealed class NeonAuth(IJSRuntime js, IConfiguration config) : AuthenticationStateProvider, IAsyncDisposable
{
    private IJSObjectReference? module;
    private DotNetObjectReference<NeonAuth>? self;

    /// <summary>The js/neon-auth.js module (also used by <see cref="DataApiSyncTransport"/>).</summary>
    internal async Task<IJSObjectReference> Module()
    {
        if (module is not null) return module;
        string url = config["Auth:Url"] ?? throw new InvalidOperationException("Auth:Url is not set in wwwroot/appsettings.json.");
        string data = config["Data:Url"] ?? throw new InvalidOperationException("Data:Url is not set in wwwroot/appsettings.json.");
        var m = await js.InvokeAsync<IJSObjectReference>("import", "./js/neon-auth.js");
        await m.InvokeVoidAsync("init", url, data);
        self = DotNetObjectReference.Create(this);
        await m.InvokeVoidAsync("subscribe", self);
        return module = m;
    }

    public async Task<AuthUser?> UserAsync()
    {
        try { return await (await Module()).InvokeAsync<AuthUser?>("session"); }
        catch (JSException) { return null; }
    }

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        var user = await UserAsync();
        if (user is null) return new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()));
        return new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(ClaimTypes.Name, user.DisplayName),
            new Claim(ClaimTypes.Email, user.Email),
        ], "neon-auth")));
    }

    [JSInvokable]
    public Task OnAuthChanged()
    {
        NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
        return Task.CompletedTask;
    }

    private async Task<AuthResult<T>> Call<T>(string fn, params object?[] args)
    {
        try { return await (await Module()).InvokeAsync<AuthResult<T>>(fn, args); }
        catch (JSException ex) { return new(false, default, ex.Message); }
    }

    public Task<AuthResult<AuthUser>> SignInAsync(string email, string password) => Call<AuthUser>("signIn", email, password);
    public Task<AuthResult<AuthUser>> SignInWithUsernameAsync(string username, string password) => Call<AuthUser>("signInWithUsername", username, password);
    public Task<AuthResult<string>> MyUsernameAsync() => Call<string>("myUsername");
    public Task<AuthResult<string>> SetUsernameAsync(string username) => Call<string>("setUsername", username);

    /// <summary>The username rule the database enforces: 3 to 32 letters, digits, dots, dashes or underscores.</summary>
    public const string UsernamePattern = "^[A-Za-z0-9._-]{3,32}$";
    public const string UsernameRule = "Use 3 to 32 letters, digits, dots, dashes or underscores.";

    public Task<AuthResult<AuthUser>> SignUpAsync(string name, string email, string password) => Call<AuthUser>("signUp", name, email, password);
    public Task<AuthResult<object>> SignOutAsync() => Call<object>("signOut");
    public Task<AuthResult<object>> UpdateNameAsync(string name) => Call<object>("updateName", name);
    public Task<AuthResult<object>> ChangePasswordAsync(string current, string next) => Call<object>("changePassword", current, next);
    public Task<AuthResult<object>> RequestPasswordResetAsync(string email, string redirectTo) => Call<object>("requestPasswordReset", email, redirectTo);
    public Task<AuthResult<object>> ResetPasswordAsync(string token, string next) => Call<object>("resetPassword", token, next);

    /// <summary>Only same-site paths ("/x", never "//host" or "https://..."), so a link can't send people elsewhere.</summary>
    public static string SafeReturn(string? url, string fallback = "/library") =>
        url is { Length: > 0 } u && u[0] == '/' && (u.Length == 1 || (u[1] != '/' && u[1] != '\\')) ? u : fallback;

    public async ValueTask DisposeAsync()
    {
        if (module is not null)
        {
            try
            {
                await module.InvokeVoidAsync("unsubscribe", self);
                await module.DisposeAsync();
            }
            catch (JSDisconnectedException) { }
        }
        self?.Dispose();
    }
}
