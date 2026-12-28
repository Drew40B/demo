using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace QuizBuzzer.Hosting;

/// <summary>Protection for the services that browsers use.</summary>
public static class BrowserSecurityExtensions
{
    /// <summary>The rate limit for pages with a form. Only sending the form counts, not opening the page.</summary>
    public const string FormRateLimit = "form";

    /// <summary>
    /// Keeps the keys that encrypt cookies in the folder in the setting "Keys:Path", so that a restart does not make the
    /// cookies useless.
    /// </summary>
    public static IServiceCollection AddStoredKeys(this IServiceCollection services, string applicationName)
    {
        services.AddDataProtection().SetApplicationName(applicationName);
        services.AddOptions<KeyManagementOptions>().Configure<IConfiguration, ILoggerFactory>(
            (options, configuration, loggers) => options.XmlRepository = new FileSystemXmlRepository(
                new DirectoryInfo(configuration.GetRequired("Keys:Path")), loggers));

        return services;
    }

    /// <summary>Adds <see cref="FormRateLimit"/>, which counts each address separately.</summary>
    public static IServiceCollection AddFormRateLimit(this IServiceCollection services, int attemptsPerMinute) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(FormRateLimit, context =>
            {
                if (!HttpMethods.IsPost(context.Request.Method))
                {
                    return RateLimitPartition.GetNoLimiter("");
                }

                var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

                return RateLimitPartition.GetFixedWindowLimiter(
                    address, _ => new() { PermitLimit = attemptsPerMinute, Window = TimeSpan.FromMinutes(1) });
            });
            // Without a message, an error page of the service would be shown instead.
            options.OnRejected = async (context, cancellationToken) =>
                await context.HttpContext.Response.WriteAsync(
                    "Too many attempts. Wait a minute, then go back and try again.", cancellationToken);
        });

    /// <summary>Tells browsers to load content only from this site, and never to show it inside another one.</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use((context, next) =>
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
}
