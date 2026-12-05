using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using AlgoSharp.Playground.Compilation;
using Microsoft.AspNetCore.Components.WebAssembly.Services;
using Microsoft.CodeAnalysis;

namespace AlgoSharp.Web.Services;

/// <summary>
/// Gets Roslyn ready in the browser, once, before the first Solve It page opens: loads the lazily loaded compiler
/// assemblies, then the reference assemblies user code compiles against (static files under /refs/, listed in
/// refs/manifest.json by scripts/netlify-build.sh). A browser has no runtime files on disk to read them from.
/// </summary>
public sealed class BrowserCompiler(HttpClient http, LazyAssemblyLoader loader)
{
    private Task? ready;

    public Task EnsureAsync()
    {
        if (ready is { IsFaulted: true } or { IsCanceled: true }) ready = null; // let a failed download be retried
        return ready ??= LoadAsync();
    }

    private async Task LoadAsync()
    {
        await loader.LoadAssembliesAsync(["Microsoft.CodeAnalysis.wasm", "Microsoft.CodeAnalysis.CSharp.wasm"]);
        string[] names = await http.GetFromJsonAsync<string[]>("refs/manifest.json") ?? [];
        var images = await Task.WhenAll(names.Select(n => http.GetByteArrayAsync($"refs/{n}")));
        UseReferences(images);
    }

    // Kept out of LoadAsync: this method touches Roslyn types, so it must not be compiled before Roslyn is loaded.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UseReferences(byte[][] images) =>
        CodeCompiler.UseReferences(images.Select(i => (MetadataReference)MetadataReference.CreateFromImage(i)));
}
