using System.Text;

namespace GrayMoon.Impact.Core.Processes;

/// <summary>Windows gives a program one text. This writes it so that the program reads the same arguments again.</summary>
internal static class WindowsCommandLine
{
    public static string Create(string program, IEnumerable<string> arguments)
    {
        // A path cannot contain a quotation mark, and the rules for a backslash do not apply to the program.
        var line = new StringBuilder().Append('"').Append(program).Append('"');
        foreach (var argument in arguments)
            Append(line.Append(' '), argument);
        return line.ToString();
    }

    private static void Append(StringBuilder line, string argument)
    {
        if (argument.Contains('\0'))
            throw new ArgumentException("An argument cannot contain a null character.", nameof(argument));

        if (argument.Length > 0 && !argument.Any(character => char.IsWhiteSpace(character) || character == '"'))
        {
            line.Append(argument);
            return;
        }

        line.Append('"');
        var backslashes = 0;
        foreach (var character in argument)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }

            // Backslashes are normal text, but before a quotation mark each one needs a second one.
            line.Append('\\', character == '"' ? backslashes * 2 + 1 : backslashes).Append(character);
            backslashes = 0;
        }

        line.Append('\\', backslashes * 2).Append('"');
    }
}
