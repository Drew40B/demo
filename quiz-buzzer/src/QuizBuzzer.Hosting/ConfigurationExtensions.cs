using Microsoft.Extensions.Configuration;

namespace QuizBuzzer.Hosting;

/// <summary>Helpers for reading settings.</summary>
public static class ConfigurationExtensions
{
    /// <summary>Returns a setting, or throws an error that names it if it is missing.</summary>
    public static string GetRequired(this IConfiguration configuration, string setting)
    {
        var value = configuration[setting];
        if (string.IsNullOrEmpty(value))
        {
            throw new InvalidOperationException($"Setting '{setting}' is not set.");
        }

        return value;
    }
}
