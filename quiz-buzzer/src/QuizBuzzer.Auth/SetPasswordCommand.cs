namespace QuizBuzzer.Auth;

/// <summary>Asks for a new password for the host.</summary>
public static class SetPasswordCommand
{
    private const int MinimumLength = 12;

    /// <summary>Returns the exit code for the program.</summary>
    public static int Run(IHostAccount account)
    {
        Console.Write($"New password for the user \"host\", at least {MinimumLength} characters: ");
        var password = Console.IsInputRedirected ? Console.ReadLine() ?? "" : ReadHidden();
        Console.WriteLine();
        if (password.Length < MinimumLength)
        {
            Console.Error.WriteLine("That password is too short. Nothing was changed.");
            return 1;
        }

        account.SetPassword(password);
        Console.WriteLine("The password is set.");

        return 0;
    }

    private static string ReadHidden()
    {
        var password = "";
        while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } key)
        {
            if (key.Key == ConsoleKey.Backspace)
            {
                password = password.Length > 0 ? password[..^1] : "";
            }
            else if (!char.IsControl(key.KeyChar))
            {
                password += key.KeyChar;
            }
        }

        return password;
    }
}
