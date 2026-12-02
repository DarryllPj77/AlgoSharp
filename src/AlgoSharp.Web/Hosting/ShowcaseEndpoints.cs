namespace AlgoSharp.Web.Hosting;

/// <summary>
/// The product showcase (wwwroot/about/index.html) is the landing page: it is served at "/" and at "/about", while
/// the app's Library home lives at "/library". The page links its own files with absolute /about/... paths, so the same
/// file works at every one of these addresses.
/// </summary>
public static class ShowcaseEndpoints
{
    public static void MapShowcase(this WebApplication app)
    {
        string page = Path.Combine(app.Environment.WebRootPath, "about", "index.html");
        IResult Serve() => TypedResults.PhysicalFile(page, "text/html; charset=utf-8");
        app.MapGet("/", Serve).ExcludeFromDescription();
        app.MapGet("/about", Serve).ExcludeFromDescription(); // routing matches "/about/" to this one too
    }
}
