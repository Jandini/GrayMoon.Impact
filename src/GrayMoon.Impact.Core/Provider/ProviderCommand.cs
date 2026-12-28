using GrayMoon.Impact.Core.Processes;

namespace GrayMoon.Impact.Core.Provider;

/// <summary>How to start the installed CodeGraph command.</summary>
/// <param name="Program">The full path of the program.</param>
/// <param name="FirstArguments">The arguments that come before those of the provider.</param>
internal sealed record ProviderCommand(string Program, IReadOnlyList<string> FirstArguments)
{
    private const string Name = "codegraph";
    private const string NpmScript = "node_modules/@colbymchenry/codegraph/npm-shim.js";

    /// <summary>The first version whose answers the evidence covers.</summary>
    public static readonly Version FirstVersion = new(1, 6, 7);

    public static ProviderCommand? Find(string? searchPath)
    {
        if (ProgramLocator.Find(Name, searchPath) is { } program)
            return new ProviderCommand(program, []);
        if (!OperatingSystem.IsWindows())
            return null;

        // On Windows npm installs a .cmd file. The command shell would read some characters of an argument as commands,
        // so the tool starts the script of that file directly.
        if (ProgramLocator.FindFile(Name + ".cmd", searchPath) is not { } launcher)
            return null;
        var folder = Path.GetDirectoryName(launcher)!;
        var script = Path.GetFullPath(Path.Combine(folder, NpmScript));
        var node = ProgramLocator.FindFile("node.exe", folder) ?? ProgramLocator.Find("node", searchPath);
        return node is not null && File.Exists(script) ? new ProviderCommand(node, [script]) : null;
    }

    public ProcessRequest Create(string folder, TimeSpan timeout, params IReadOnlyList<string> arguments) =>
        new(Program, [.. FirstArguments, .. arguments], folder)
        {
            Timeout = timeout,
            Environment = new Dictionary<string, string?> { ["DO_NOT_TRACK"] = "1" },
        };
}
