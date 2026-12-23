using System.Text.Json;

namespace ModernIIS.Ashby;

/// <summary>Says that Node.js is too old, instead of the riddles that the tools give then.</summary>
public static class NodeVersion
{
    /// <summary>The ones that say which Node.js they need, and then fail in a way that nobody understands.</summary>
    public static readonly string[] Tools = ["vite", "next", "@angular/cli", "astro"];

    /// <summary>The same as after the installation, from the list of packages that a project keeps.</summary>
    public static async Task CheckListAsync(string folder)
    {
        var file = Path.Combine(folder, "package-lock.json");
        if (!File.Exists(file)) return;
        List<(string Name, string Needed)> all = [];
        try
        {
            using var list = JsonDocument.Parse(await File.ReadAllTextAsync(file));
            if (!list.RootElement.TryGetProperty("packages", out var packages)) return;
            foreach (var tool in Tools)
                if (packages.TryGetProperty("node_modules/" + tool, out var package) && package.TryGetProperty("engines", out var engines) && engines.ValueKind == JsonValueKind.Object && engines.TryGetProperty("node", out var node) && node.GetString() is { } needed) all.Add((tool, needed));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return; }
        foreach (var (name, needed) in all) await CompareAsync(folder, name, needed);
    }

    public static async Task CheckAsync(string folder, string packageFile)
    {
        if (!File.Exists(packageFile)) return;
        string? needed = null, name = null;
        try
        {
            using var package = JsonDocument.Parse(await File.ReadAllTextAsync(packageFile));
            if (package.RootElement.TryGetProperty("engines", out var engines) && engines.ValueKind == JsonValueKind.Object && engines.TryGetProperty("node", out var node)) needed = node.GetString();
            if (package.RootElement.TryGetProperty("name", out var title)) name = title.GetString();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return; }
        if (!string.IsNullOrWhiteSpace(needed)) await CompareAsync(folder, name ?? "This project", needed);
    }

    private static async Task CompareAsync(string folder, string name, string needed)
    {
        var version = (await Tool.ReadAsync(folder, "node", "--version")).TrimStart('v');
        if (Allows(needed, version) == false) throw new StepException($"{name} needs Node.js {needed}, and this machine has {version}. Install a newer Node.js with Components.");
    }

    /// <summary>Null when the range is written in a way that is not known here. Then the tools themselves are left to judge.</summary>
    public static bool? Allows(string range, string version)
    {
        if (!Version.TryParse(version.Split('-')[0], out var own)) return null;
        var known = true;
        var allowed = range.Split("||").Any(part =>
        {
            // ">= 20" is the same as ">=20".
            var words = System.Text.RegularExpressions.Regex.Replace(part.Trim(), @"([<>=~^])\s+", "$1").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.All(w => { if (One(w, own) is { } yes) return yes; known = false; return false; });
        });
        return allowed ? true : known ? false : null;
    }

    private static bool? One(string word, Version own)
    {
        var sign = new string([.. word.TakeWhile(c => c is '<' or '>' or '=' or '^' or '~')]);
        var numbers = word[sign.Length..].TrimStart('v').Split('-')[0].Split('.').TakeWhile(n => n is not ("x" or "X" or "*")).ToList();
        if (numbers.Count == 0) return true;
        if (numbers.Count > 3 || numbers.Any(n => !int.TryParse(n, out _))) return null;
        var parts = numbers.Select(int.Parse).ToList();
        var from = new Version(parts[0], parts.ElementAtOrDefault(1), parts.ElementAtOrDefault(2));
        Version Next(int count) => count == 1 ? new(from.Major + 1, 0, 0) : count == 2 ? new(from.Major, from.Minor + 1, 0) : new(from.Major, from.Minor, from.Build + 1);
        return sign switch
        {
            ">=" => own >= from,
            ">" => own >= Next(parts.Count),
            "<" => own < from,
            "<=" => own < Next(parts.Count),
            "^" => own >= from && own < (from.Major > 0 ? Next(1) : Next(Math.Min(parts.Count, 2))),
            "~" => own >= from && own < Next(Math.Min(parts.Count, 2)),
            "" or "=" => own >= from && own < Next(parts.Count),
            _ => null,
        };
    }
}
