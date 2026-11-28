using System.Text.RegularExpressions;

namespace AetheriumForge.Core.Tests.App.Shell;

/// <summary>Guards IMPLEMENTATION_GUIDE §14 "No hex colours in views": colours live only in <c>src\AetheriumForge.App\Theme</c>.</summary>
public sealed partial class DesignSystemTests
{
    [Fact]
    public void Views_ContainNoHexColours()
    {
        var app = Path.Combine(RepositoryRoot(), "src", "AetheriumForge.App");
        var theme = Path.Combine(app, "Theme") + Path.DirectorySeparatorChar;

        var offenders = Directory.EnumerateFiles(app, "*.axaml", SearchOption.AllDirectories)
            .Where(file => !file.StartsWith(theme, StringComparison.OrdinalIgnoreCase) && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .SelectMany(file => File.ReadLines(file).Select((line, index) => (file, line, index)))
            .Where(entry => HexColour().IsMatch(entry.line))
            .Select(entry => $"{Path.GetFileName(entry.file)}:{entry.index + 1}")
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Theme_DefinesEveryBrushInBothVariants()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "AetheriumForge.App", "Theme", "AetheriumTheme.axaml"));
        var dark = text[text.IndexOf("x:Key=\"Dark\"", StringComparison.Ordinal)..text.IndexOf("x:Key=\"Light\"", StringComparison.Ordinal)];
        var light = text[text.IndexOf("x:Key=\"Light\"", StringComparison.Ordinal)..];

        Assert.Equal(BrushKeys(dark), BrushKeys(light));
    }

    private static List<string> BrushKeys(string section) => [.. BrushKey().Matches(section).Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal)];

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "AetheriumForge.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (AetheriumForge.slnx) was not found.");
    }

    [GeneratedRegex("\"#[0-9A-Fa-f]{3,8}\"")]
    private static partial Regex HexColour();

    [GeneratedRegex("SolidColorBrush x:Key=\"(\\w+)\"")]
    private static partial Regex BrushKey();
}
