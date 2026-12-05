using AlgoSharp.Playground;
using AlgoSharp.Playground.Execution;
using AlgoSharp.Web.Components;
using AlgoSharp.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.AspNetCore.Components.WebAssembly.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<ClientRoutes>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddScoped<SoundCues>();

// Solve It: Roslyn compiles in this browser and the instrumented assembly runs in the same Web Worker runner the
// server-hosted app uses in Sandbox:Mode=Browser. Nothing is sent to a server.
var sandbox = new SandboxOptions();
builder.Services.AddSingleton(sandbox);
builder.Services.AddSingleton<ICodeExecutor>(new BrowserModeExecutor(sandbox.BrowserMessage));
builder.Services.AddSingleton(new Quotas(new QuotaLimits(PerCallerPer10Minutes: 60, PerCallerPerDay: 2000, PerCallerConcurrent: 1, GlobalPerMinute: 60), TimeProvider.System));
builder.Services.AddSingleton(sp => new PlaygroundService(sp.GetRequiredService<ICodeExecutor>(), sandbox));
builder.Services.AddSingleton<LazyAssemblyLoader>();
builder.Services.AddScoped<BrowserCompiler>();
builder.Services.AddScoped<BrowserRunner>();
builder.Services.AddScoped<LocalLibrary>();
// My Problems: local-first in IndexedDB, synced to the account through Neon's Data API.
builder.Services.AddScoped<AlgoSharp.Playground.Library.ILibrarySyncTransport, DataApiSyncTransport>();
builder.Services.AddScoped<LibrarySync>();
builder.Services.AddSingleton<AlgoSharp.Accounts.AccountsStatus>();
builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();
// Accounts: Neon Managed Better Auth in the browser (Services/NeonAuth.cs).
builder.Services.AddScoped<NeonAuth>();
builder.Services.AddScoped<AuthenticationStateProvider>(sp => sp.GetRequiredService<NeonAuth>());

await builder.Build().RunAsync();
