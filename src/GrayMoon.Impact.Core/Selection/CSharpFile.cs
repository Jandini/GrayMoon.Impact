using System.Text;
using System.Text.RegularExpressions;

namespace GrayMoon.Impact.Core.Selection;

/// <param name="Name">The name as the result file writes it, for example "Core.Tests.UserTests" or "Core.Outer+Inner".</param>
/// <param name="IsConcreteTestClass">A public class with its own tests that is not nested, generic, abstract, static or partial.</param>
internal sealed record CSharpType(string Name, bool IsConcreteTestClass);

/// <summary>
/// The types and the names in the text of a C# file. This is not a compiler. For each text that it does not understand
/// it gives null, and the tool then selects the whole project.
/// </summary>
/// <param name="Types">Null when the file has conditional code, an odd name or an error.</param>
/// <param name="Names">All names outside comments and strings.</param>
/// <param name="HasPartialWord">The word "partial" is in the text, also in a comment.</param>
internal sealed partial record CSharpFile(IReadOnlyList<CSharpType>? Types, IReadOnlySet<string> Names, bool HasPartialWord)
{
    /// <summary>The file has a use of an xUnit test attribute, or a name that looks the same.</summary>
    public bool HasTests => Names.Contains("Fact") || Names.Contains("Theory");

    public static CSharpFile Read(string text)
    {
        var (tokens, isComplete) = Tokenize(text);
        return new CSharpFile(isComplete ? new TypeReader(tokens).Read() : null, tokens.Where(IsName).ToHashSet(StringComparer.Ordinal), PartialWord().IsMatch(text));
    }

    [GeneratedRegex(@"\bpartial\b", RegexOptions.CultureInvariant)]
    private static partial Regex PartialWord();

    private static bool IsName(string token) => char.IsLetter(token[0]) || token[0] == '_';

    /// <summary>Names and single characters, without white space, comments, strings and preprocessor lines.</summary>
    private static (List<string> Tokens, bool IsComplete) Tokenize(string text)
    {
        var tokens = new List<string>();
        var isComplete = true;
        var isLineStart = true;
        var position = 0;
        while (position < text.Length)
        {
            var character = text[position];
            if (character is '\n' or '\r')
            {
                isLineStart = true;
                position++;
            }
            else if (char.IsWhiteSpace(character) || character == '\uFEFF')
            {
                position++;
            }
            else if (character == '#' && isLineStart)
            {
                var end = EndOfLine(text, position);
                var directive = text[(position + 1)..end].TrimStart();
                // Only the compiler knows which part of a conditional text is active.
                if (directive.StartsWith("if", StringComparison.Ordinal) || directive.StartsWith("el", StringComparison.Ordinal))
                    isComplete = false;
                position = end;
            }
            else
            {
                isLineStart = false;
                if (SkipCommentOrString(text, position) is { } next)
                {
                    if (next < 0)
                        return (tokens, false);
                    if (text[position] != '/')
                        tokens.Add("\"");
                    position = next;
                }
                else if (char.IsLetterOrDigit(character) || character == '_')
                {
                    var start = position;
                    while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] == '_'))
                        position++;
                    tokens.Add(text[start..position]);
                }
                else if (character == '@' && position + 1 < text.Length)
                {
                    // The name after "@" is not a keyword. The sign stays, so that it cannot look like one.
                    var start = position++;
                    while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] == '_'))
                        position++;
                    tokens.Add(text[start..position]);
                }
                else
                {
                    // An escape in a name, such as \u0041, is correct C# that this reader does not know.
                    isComplete &= character != '\\';
                    tokens.Add(character.ToString());
                    position++;
                }
            }
        }

        return (tokens, isComplete);
    }

    /// <summary>The position after the comment or string that starts here, -1 when it has no end, or null when none starts here.</summary>
    private static int? SkipCommentOrString(string text, int position)
    {
        if (text[position] == '/' && position + 1 < text.Length)
        {
            if (text[position + 1] == '/')
                return EndOfLine(text, position);
            if (text[position + 1] == '*')
                return text.IndexOf("*/", position + 2, StringComparison.Ordinal) is >= 0 and var end ? end + 2 : -1;
            return null;
        }

        if (text[position] == '\'')
        {
            for (var index = position + 1; index < text.Length && text[index] != '\n'; index++)
            {
                if (text[index] == '\\')
                    index++;
                else if (text[index] == '\'')
                    return index + 1;
            }

            return -1;
        }

        var start = position;
        var isVerbatim = false;
        var isInterpolated = false;
        for (; start < text.Length && text[start] is '$' or '@'; start++)
        {
            isVerbatim |= text[start] == '@';
            isInterpolated |= text[start] == '$';
        }

        if (start >= text.Length || text[start] != '"')
            return null;

        var quotes = 0;
        while (start + quotes < text.Length && text[start + quotes] == '"')
            quotes++;
        if (quotes >= 3 && !isVerbatim)
            return SkipRawString(text, start + quotes, quotes);

        return SkipString(text, start + 1, isVerbatim, isInterpolated);
    }

    private static int SkipRawString(string text, int position, int quotes)
    {
        var end = text.IndexOf(new string('"', quotes), position, StringComparison.Ordinal);
        if (end < 0)
            return -1;
        while (end < text.Length && text[end] == '"')
            end++;
        return end;
    }

    private static int SkipString(string text, int position, bool isVerbatim, bool isInterpolated)
    {
        while (position < text.Length)
        {
            var character = text[position];
            var isDouble = position + 1 < text.Length && text[position + 1] == character;
            if (character == '"')
            {
                if (!isVerbatim || !isDouble)
                    return position + 1;
                position += 2;
            }
            else if (character == '\\' && !isVerbatim)
            {
                position += 2;
            }
            else if (character == '{' && isInterpolated)
            {
                if (isDouble)
                {
                    position += 2;
                    continue;
                }

                position = SkipExpression(text, position + 1);
                if (position < 0)
                    return -1;
            }
            else if (character == '\n' && !isVerbatim)
            {
                return -1;
            }
            else
            {
                position++;
            }
        }

        return -1;
    }

    /// <summary>The position after the brace that ends the expression in an interpolated string.</summary>
    private static int SkipExpression(string text, int position)
    {
        for (var depth = 1; position < text.Length;)
        {
            if (SkipCommentOrString(text, position) is { } next)
            {
                if (next < 0)
                    return -1;
                position = next;
                continue;
            }

            depth += text[position] switch { '{' => 1, '}' => -1, _ => 0 };
            position++;
            if (depth == 0)
                return position;
        }

        return -1;
    }

    private static int EndOfLine(string text, int position) =>
        text.IndexOf('\n', position) is >= 0 and var end ? end : text.Length;

    private sealed class TypeReader(List<string> tokens)
    {
        private enum ScopeKind
        {
            Namespace,
            Type,
            Other,
        }

        private sealed class Scope(ScopeKind kind, string name)
        {
            public ScopeKind Kind { get; } = kind;

            /// <summary>The prefix for the names in this scope, with its separator at the end.</summary>
            public string Prefix { get; set; } = name;

            public int TypeIndex { get; init; } = -1;
        }

        private readonly List<CSharpType> _types = [];
        private readonly Stack<Scope> _scopes = new([new Scope(ScopeKind.Namespace, "")]);
        private readonly HashSet<string> _modifiers = new(StringComparer.Ordinal);

        /// <summary>The number of open parentheses outside each open brace.</summary>
        private readonly Stack<int> _outerParentheses = new();

        // A type or a namespace whose "{" did not come yet.
        private Scope? _next;
        private int _parentheses;

        public IReadOnlyList<CSharpType>? Read()
        {
            // Tests say if a class with the correct form is a test class, so they come from its own body.
            var candidates = new HashSet<int>();
            var withTests = new HashSet<int>();

            for (var index = 0; index < tokens.Count; index++)
            {
                var token = tokens[index];
                var scope = _scopes.Peek();
                switch (token)
                {
                    case "{":
                        _scopes.Push(_parentheses == 0 && _next is not null ? _next : new Scope(ScopeKind.Other, ""));
                        if (_parentheses == 0)
                            _next = null;
                        _outerParentheses.Push(_parentheses);
                        _parentheses = 0;
                        _modifiers.Clear();
                        continue;
                    case "}":
                        if (_scopes.Count == 1 || _parentheses != 0)
                            return null;
                        _scopes.Pop();
                        _parentheses = _outerParentheses.Pop();
                        _modifiers.Clear();
                        continue;
                    case "(" or "[":
                        _parentheses++;
                        if (token == "[" && _parentheses == 1 && scope.Kind == ScopeKind.Type && IsTestAttribute(index + 1))
                            withTests.Add(scope.TypeIndex);
                        continue;
                    case ")" or "]":
                        if (--_parentheses < 0)
                            return null;
                        continue;
                    case ";" when _parentheses == 0:
                        if (_next is { Kind: ScopeKind.Namespace })
                            scope.Prefix = _next.Prefix;
                        _next = null;
                        _modifiers.Clear();
                        continue;
                }

                if (scope.Kind == ScopeKind.Other || _parentheses > 0 || _next is not null)
                    continue;

                if (token == "namespace")
                {
                    var name = new StringBuilder();
                    while (index + 1 < tokens.Count && tokens[index + 1] is not ("{" or ";"))
                        name.Append(tokens[++index]);
                    _next = new Scope(ScopeKind.Namespace, $"{scope.Prefix}{name}.");
                    continue;
                }

                if (!IsTypeKeyword(index))
                {
                    _modifiers.Add(token);
                    continue;
                }

                if (token == "delegate")
                {
                    _types.Add(new CSharpType("", false));
                    continue;
                }

                var isClass = token is "class" or "record";
                if (token == "record" && tokens[index + 1] is "class" or "struct")
                    isClass = tokens[++index] == "class";
                if (index + 2 >= tokens.Count || !IsName(tokens[++index]))
                    return null;

                var typeName = scope.Prefix + tokens[index];
                if (isClass
                    && scope.Kind == ScopeKind.Namespace
                    && tokens[index + 1] != "<"
                    && _modifiers.Contains("public")
                    && !_modifiers.Overlaps(["abstract", "static", "partial", "file"]))
                {
                    candidates.Add(_types.Count);
                }

                _next = new Scope(ScopeKind.Type, typeName + "+") { TypeIndex = _types.Count };
                _types.Add(new CSharpType(typeName, false));
            }

            if (_scopes.Count != 1 || _parentheses != 0)
                return null;
            return [.. _types.Select((type, index) => type with { IsConcreteTestClass = candidates.Contains(index) && withTests.Contains(index) })];
        }

        private bool IsTypeKeyword(int index)
        {
            var token = tokens[index];
            if (token is not ("class" or "struct" or "interface" or "enum" or "record" or "delegate"))
                return false;

            // "where T : class" and "= delegate { }" are not declarations.
            var before = index == 0 ? ";" : tokens[index - 1];
            if (before is ":" or "," or "=" or ">")
                return false;
            // "record" can also be the name of a member.
            return token != "record" || (index + 1 < tokens.Count && IsName(tokens[index + 1]));
        }

        /// <summary>The attributes "Fact" and "Theory", with or without a namespace, also after a different attribute.</summary>
        private bool IsTestAttribute(int index)
        {
            var depth = 0;
            for (var isStart = true; index < tokens.Count; index++)
            {
                var token = tokens[index];
                if (token is "]" && depth == 0)
                    return false;
                depth += token switch { "(" or "[" or "{" => 1, ")" or "]" or "}" => -1, _ => 0 };
                if (depth != 0)
                    continue;
                if (isStart && token is "Fact" or "Theory" && index + 1 < tokens.Count && tokens[index + 1] is "]" or "(" or ",")
                    return true;
                isStart = token is "," or "." || (token is ":" && isStart) || (isStart && IsName(token) && tokens[index + 1] is "." or ":");
            }

            return false;
        }
    }
}
