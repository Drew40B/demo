using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;

namespace QuizBuzzer.Web;

/// <summary>Sets up the parts of the request pipeline that need more than one line.</summary>
public static class WebApplicationExtensions
{
    /// <summary>Tells browsers to load content only from this site, and never to show it inside another one.</summary>
    public static void UseSecurityHeaders(this WebApplication app) => app.Use((context, next) =>
    {
        var headers = context.Response.Headers;
        // Inline styles are allowed because Blazor uses them for its reconnecting message.
        headers.ContentSecurityPolicy =
            "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; " +
            "base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "same-origin";

        return next(context);
    });

    /// <summary>Signs the host out. A form post with a hidden token, so that another site cannot trigger it.</summary>
    public static void MapLogout(this WebApplication app) =>
        app.MapPost("/logout", async (HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            await context.SignOutAsync();

            return Results.LocalRedirect("/");
        });
}
