using System.Text.RegularExpressions;

namespace ModernIIS.Tests;

/// <summary>Reads the source, because the manager itself needs a screen.</summary>
public sealed partial class HelpTests
{
    private static readonly string Manager = Path.GetFullPath(Path.Combine(TestServer.SampleApp, "../../../../../src/Rath"));

    [GeneratedRegex(@"^## .+ \{#([a-z0-9-]+)\}$", RegexOptions.Multiline)] private static partial Regex Section();
    [GeneratedRegex(@"\]\(([^)]+)\)")] private static partial Regex Link();
    [GeneratedRegex(@"""([a-z]+(?:-[a-z]+)*#[a-z-]+)""")] private static partial Regex Topic();
    [GeneratedRegex(@"help: ""([a-z-]+)""|Help\.Open\(""([a-z-]+)""\)|, ""([a-z-]+)""\),\r?$", RegexOptions.Multiline)] private static partial Regex Article();

    /// <summary>So that nobody publishes a version without telling what is new.</summary>
    [Fact]
    public void This_version_is_in_the_changelog() => Assert.Contains($"## Version {Release.Own} {{#", File.ReadAllText(Path.Combine(Manager, "Help", "changelog.md")));

    /// <summary>A color outside the palette would stay bright in dark mode, and an unknown one would close the manager.</summary>
    [Fact]
    public void Every_color_of_the_manager_has_a_dark_one()
    {
        var palette = Regex.Matches(File.ReadAllText(Path.Combine(Manager, "Look.cs")), @"\[""(#[0-9A-F]{6})""\] =").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.True(palette.Count > 40, $"Only {palette.Count} colors were found, so this test no longer sees them.");
        // Icons have the same colors in both, and so has the output of an app.
        var code = Directory.GetFiles(Manager, "*.cs").Where(f => Path.GetFileName(f) is not ("Look.cs" or "Icons.cs")).SelectMany(File.ReadAllLines).Where(l => !l.Contains("_console = new Border")).ToList();
        Assert.DoesNotContain(code, l => l.Contains("Brush.Parse(") || l.Contains("Brushes.White") || l.Contains("Brushes.Black") || l.Contains("Color.Parse("));
        var used = code.SelectMany(l => Regex.Matches(l, @"""(#[0-9A-Fa-f]{6,8})""").Select(m => m.Groups[1].Value))
            .Concat(Regex.Matches(File.ReadAllText(Path.Combine(Manager, "App.axaml")), @"Shade '([^']+)'").Select(m => m.Groups[1].Value)).ToList();
        Assert.True(used.Count > 80, $"Only {used.Count} uses were found, so this test no longer sees them.");
        Assert.DoesNotContain(used, c => !palette.Contains(c));
    }

    [Fact]
    public void Every_help_icon_and_link_leads_somewhere()
    {
        var articles = Directory.GetFiles(Path.Combine(Manager, "Help"), "*.md").ToDictionary(f => Path.GetFileNameWithoutExtension(f), f => File.ReadAllText(f).ReplaceLineEndings("\n"));
        var known = articles.SelectMany(a => Section().Matches(a.Value).Select(m => $"{a.Key}#{m.Groups[1].Value}").Prepend(a.Key)).ToHashSet();
        var code = Directory.GetFiles(Manager, "*.cs").ToDictionary(f => Path.GetFileName(f), File.ReadAllText);
        code["SiteChecker.cs"] = File.ReadAllText(Path.Combine(Manager, "../Karen/SiteChecker.cs"));
        var used = articles.SelectMany(a => Link().Matches(a.Value).Select(m => (From: a.Key, To: m.Groups[1].Value)))
            .Concat(code.SelectMany(c => Topic().Matches(c.Value).Select(m => (From: c.Key, To: m.Groups[1].Value))))
            .Concat(code.SelectMany(c => Article().Matches(c.Value).Select(m => (From: c.Key, To: m.Groups.Values.Skip(1).First(g => g.Success).Value)))).ToList();

        Assert.True(used.Count > 80, $"Only {used.Count} references were found, so this test no longer sees them.");
        Assert.DoesNotContain(used, u => !known.Contains(u.To));
        // An article that is not in the contents would never be found by anybody.
        Assert.All(articles.Keys, id => Assert.Contains($"\"{id}\"", code["Help.cs"].Split("];")[0]));
    }
}
