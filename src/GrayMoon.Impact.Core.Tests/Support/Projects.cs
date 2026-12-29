namespace GrayMoon.Impact.Core.Tests.Support;

/// <summary>The text of fixture projects.</summary>
internal static class Projects
{
    public const string XunitOnVsTest = """
        <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
        <PackageReference Include="xunit" Version="2.9.3" />
        <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
        """;

    public const string XunitV3 = """<PackageReference Include="xunit.v3" Version="3.2.2" />""";

    public const string OneTest = "public class T { [Xunit.Fact] public void Passes() { } }";

    public static string Library(string items = "", string properties = "") => $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFramework>net10.0</TargetFramework>{properties}</PropertyGroup>
          <ItemGroup>{items}</ItemGroup>
        </Project>
        """;

    public static string Reference(string path) => $"""<ProjectReference Include="{path}" />""";
}
