using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GrayMoon.Impact.Cli.Output;

/// <summary>
/// Removes characters that can control a terminal or hide text. A file name or a test can contain them.
/// </summary>
internal static partial class TextCleaner
{
    public static string Clean(string text) => Remove(text, keepLines: false);

    /// <summary>Keeps the line breaks.</summary>
    public static string CleanLines(string text) => Remove(text, keepLines: true);

    private static string Remove(string text, bool keepLines)
    {
        var clean = new StringBuilder(text.Length);
        foreach (var character in TerminalSequence().Replace(text, ""))
        {
            if (character == '\t')
                clean.Append("    ");
            else if (character == '\n' && keepLines)
                clean.Append('\n');
            // The category "Format" has the characters that change the direction of the text.
            else if (!char.IsControl(character) && char.GetUnicodeCategory(character) != UnicodeCategory.Format)
                clean.Append(character);
        }

        return clean.ToString();
    }

    [GeneratedRegex(@"\x1b(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1b]*(\x07|\x1b\\)?)")]
    private static partial Regex TerminalSequence();
}
