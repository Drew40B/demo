using Microsoft.Extensions.Logging;

namespace QuizBuzzer.Hosting;

/// <summary>Makes logs short enough to follow what happened.</summary>
public static class LoggingExtensions
{
    /// <summary>Writes one line for each event, with the time. Leaves out the web server's own messages about each request.</summary>
    /// <remarks>Otherwise the health checks alone would write most of the log. Warnings and errors are still shown.</remarks>
    public static ILoggingBuilder AddShortLogs(this ILoggingBuilder logging) => logging
        .AddFilter("Microsoft.AspNetCore", LogLevel.Warning)
        .AddSimpleConsole(console =>
        {
            console.SingleLine = true;
            console.TimestampFormat = "HH:mm:ss ";
        });
}
