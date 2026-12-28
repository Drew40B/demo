namespace QuizBuzzer.Game.Storage;

/// <summary>Reads the Lua scripts that run inside Redis.</summary>
public static class RedisScripts
{
    /// <remarks>The project file embeds the scripts in the assembly, so there are no separate files to deploy.</remarks>
    public static string Read(string name)
    {
        using var stream = typeof(RedisScripts).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);

        return reader.ReadToEnd();
    }
}
