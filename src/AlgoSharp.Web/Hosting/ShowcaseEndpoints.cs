namespace AlgoSharp.Web.Hosting;

/// <summary>
/// The product showcase (wwwroot/about/index.html) is the landing page at "/" and at "/about", while the app's
/// Library home lives at "/library". When <c>Showcase:Url</c> is set (production: the copy hosted on Netlify), both
/// addresses redirect there instead; otherwise this server serves the page itself. The page links its own files with
/// absolute /about/... paths, so the same file works at every one of these addresses.
/// </summary>
public static class ShowcaseEndpoints
{
    public static void MapShowcase(this WebApplication app)
    {
        string? hosted = app.Configuration["Showcase:Url"];
        IResult Serve()
        {
            if (Uri.TryCreate(hosted, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps)
                return TypedResults.Redirect(url.AbsoluteUri); // 302: the showcase can move again without stale caches
            return TypedResults.PhysicalFile(Path.Combine(app.Environment.WebRootPath, "about", "index.html"), "text/html; charset=utf-8");
        }
        app.MapGet("/", Serve).ExcludeFromDescription();
        app.MapGet("/about", Serve).ExcludeFromDescription(); // routing matches "/about/" to this one too
    }
}
