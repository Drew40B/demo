using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using QuizBuzzer.Certificates;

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

    /// <summary>
    /// Offers the certificate of the authority that issued this site's own, for scripts/trust-ca.sh. It is public, and
    /// does not include the private key.
    /// </summary>
    public static void MapAuthority(this WebApplication app) =>
        app.MapGet("/ca.crt", (ServiceCertificates certificates) =>
            Results.Text(certificates.Authority.ExportCertificatePem(), "application/x-pem-file"));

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
