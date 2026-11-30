using System.Xml.Linq;

namespace AetheriumForge.Core.Tests.App.Shell;

/// <summary>
/// Guards IMPLEMENTATION_GUIDE §14 "Accessibility": every icon button (a button whose visible content is a glyph such as ↻, ▲ or ✕, with no
/// words) has an <c>AutomationProperties.Name</c>, so a screen reader can say what it does.
/// </summary>
public sealed class AccessibilityTests
{
    private const string AutomationName = "AutomationProperties.Name";

    private static readonly HashSet<string> _buttonTypes = new(StringComparer.Ordinal)
    {
        "Button", "ToggleButton", "RepeatButton", "SplitButton", "DropDownButton", "HyperlinkButton", "ConfirmFlyout",
    };

    [Fact]
    public void Views_EveryIconButtonHasAnAccessibleName()
    {
        var app = Path.Combine(RepositoryRoot(), "src", "AetheriumForge.App");
        var obj = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";

        var offenders = Directory.EnumerateFiles(app, "*.axaml", SearchOption.AllDirectories)
            .Where(file => !file.Contains(obj, StringComparison.OrdinalIgnoreCase))
            .SelectMany(file => UnnamedIconButtons(File.ReadAllText(file)).Select(line => $"{Path.GetFileName(file)}:{line}"))
            .ToList();

        Assert.Empty(offenders);
    }

    [Theory]
    [InlineData("<Button Content=\"↻\" />", 1)]
    [InlineData("<Button Content=\"↻\" AutomationProperties.Name=\"Reload\" />", 0)]
    [InlineData("<Button Content=\"Reload\" />", 0)]
    [InlineData("<Button Content=\"{Binding Label}\" />", 0)]
    [InlineData("<Button><TextBlock Text=\"▲\" /></Button>", 1)]
    [InlineData("<Button><StackPanel><TextBlock Text=\"▲\" /><TextBlock Text=\"Up\" /></StackPanel></Button>", 0)]
    [InlineData("<Button><Button.Flyout><MenuFlyout /></Button.Flyout><Image /></Button>", 1)]
    [InlineData("<ToggleButton Content=\"☰\" />", 1)]
    public void UnnamedIconButtons_Sample_FindsOnlyUnnamedGlyphButtons(string button, int expected)
    {
        var view = $"<UserControl xmlns=\"https://github.com/avaloniaui\">{button}</UserControl>";

        Assert.Equal(expected, UnnamedIconButtons(view).Count);
    }

    /// <summary>Finds the buttons of a view whose visible content has no words and that have no accessible name.</summary>
    /// <returns>The line numbers.</returns>
    private static List<int> UnnamedIconButtons(string axaml)
    {
        var document = XDocument.Parse(axaml, LoadOptions.SetLineInfo);
        return [.. document.Descendants()
            .Where(element => _buttonTypes.Contains(element.Name.LocalName) && element.Attribute(AutomationName) is null && IsIconOnly(element))
            .Select(element => ((System.Xml.IXmlLineInfo)element).LineNumber)];
    }

    private static bool IsIconOnly(XElement button)
    {
        if (button.Attribute("Content") is { } content)
        {
            return !IsBinding(content.Value) && !HasWords(content.Value);
        }

        // Inline content: the elements that are not property elements (Button.Flyout and the like).
        var children = button.Elements().Where(child => !child.Name.LocalName.Contains('.', StringComparison.Ordinal)).ToList();
        if (children.Count == 0)
        {
            return !HasWords(button.Value);
        }

        var texts = children.DescendantsAndSelf()
            .Where(element => !element.Name.LocalName.Contains('.', StringComparison.Ordinal))
            .SelectMany(element => element.Attributes().Where(a => a.Name.LocalName is "Text" or "Content").Select(a => a.Value))
            .ToList();
        return !texts.Any(text => IsBinding(text) || HasWords(text));
    }

    private static bool IsBinding(string value) => value.TrimStart().StartsWith('{');

    private static bool HasWords(string value) => value.Any(char.IsLetterOrDigit);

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
}
