namespace AlgoSharp.Web.Hosting;

/// <summary>
/// After the move to Netlify (docs/MIGRATION-NETLIFY-NEON.md, Phase 7): when <c>Moved:Url</c> is set, every request
/// except the health probe is sent to the same path and query on that site, so old links and bookmarks keep working.
/// A 302 while the move is watched (it can still be rolled back); switch <c>Moved:Permanent</c> on once it is final.
/// </summary>
public static class MovedEndpoints
{
    public static void UseMovedRedirect(this WebApplication app)
    {
        if (!Uri.TryCreate(app.Configuration["Moved:Url"], UriKind.Absolute, out var target) || target.Scheme != Uri.UriSchemeHttps)
            return;
        bool permanent = app.Configuration.GetValue("Moved:Permanent", false);
        string origin = target.GetLeftPart(UriPartial.Authority);
        app.Use((ctx, next) =>
        {
            if (ctx.Request.Path.StartsWithSegments("/healthz")) return next(ctx);
            ctx.Response.Redirect(origin + ctx.Request.PathBase + ctx.Request.Path + ctx.Request.QueryString, permanent);
            return Task.CompletedTask;
        });
    }
}
