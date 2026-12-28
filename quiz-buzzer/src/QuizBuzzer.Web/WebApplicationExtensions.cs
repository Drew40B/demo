using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using QuizBuzzer.Certificates;

namespace QuizBuzzer.Web;

/// <summary>Sets up the parts of the request pipeline that need more than one line.</summary>
public static class WebApplicationExtensions
{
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
