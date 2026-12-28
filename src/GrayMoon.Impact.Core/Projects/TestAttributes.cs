using System.Text.RegularExpressions;

namespace GrayMoon.Impact.Core.Projects;

/// <summary>Finds an attribute with the name Fact or Theory in the text of a source file, with or without a namespace.</summary>
internal static partial class TestAttributes
{
    public static bool ExistIn(IEnumerable<string> files)
    {
        foreach (var file in files)
        {
            var pattern = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".cs" => CSharp(),
                ".fs" => FSharp(),
                ".vb" => VisualBasic(),
                _ => null,
            };

            try
            {
                if (pattern is not null && File.Exists(file) && pattern.IsMatch(File.ReadAllText(file)))
                    return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ImpactException(ImpactExitCode.Analysis, $"The source file '{file}' cannot be read: {ex.Message}", ex);
            }
        }

        return false;
    }

    [GeneratedRegex(@"\[\s*(?:[^\[\]\r\n]*,\s*)?(?:[\w.:]+[.:])?(?:Fact|Theory)(?:Attribute)?\s*[\](,]")]
    private static partial Regex CSharp();

    [GeneratedRegex(@"\[<\s*(?:[^\[\]\r\n]*;\s*)?(?:[\w.]+\.)?(?:Fact|Theory)(?:Attribute)?\s*(?:>\]|\(|;)")]
    private static partial Regex FSharp();

    [GeneratedRegex(@"<\s*(?:[^<>\r\n]*,\s*)?(?:[\w.]+\.)?(?:Fact|Theory)(?:Attribute)?\s*[>(,]", RegexOptions.IgnoreCase)]
    private static partial Regex VisualBasic();
}
