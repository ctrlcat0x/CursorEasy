using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace CursorEasy;

internal sealed record CursorPack(string Id, string Name, string SourceName, CursorAsset[] Assets,
    IReadOnlyDictionary<string, CursorAsset> Roles);

internal sealed record CursorAsset(string Name, string Resource)
{
    public string PathOnDisk => _path ??= Materialize();
    private string? _path;

    private string Materialize()
    {
        using var source = Catalog.Open(Resource);
        byte[] bytes = new byte[source.Length];
        source.ReadExactly(bytes);
        string directory = System.IO.Path.Combine(Catalog.DataDirectory, "cursors", Convert.ToHexString(SHA256.HashData(bytes)));
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, Name);
        if (File.Exists(path))
            return path;

        string temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        return path;
    }
}

internal static class Catalog
{
    public static readonly string DataDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CursorEasy");

    public static readonly string[] RoleKeys =
    [
        "Arrow", "Help", "AppStarting", "Wait", "Crosshair", "IBeam", "NWPen", "No",
        "SizeNS", "SizeWE", "SizeNWSE", "SizeNESW", "SizeAll", "UpArrow", "Hand", "Pin", "Person"
    ];

    public static readonly string[] RoleLabels =
    [
        "Normal select", "Help select", "Working in background", "Busy", "Precision select",
        "Text select", "Handwriting", "Unavailable", "Vertical resize", "Horizontal resize",
        "Diagonal resize ↘", "Diagonal resize ↙", "Move", "Alternate select", "Link select",
        "Location select", "Person select"
    ];

    private static readonly string[] RoleTokens =
    [
        "pointer", "help", "working|work", "busy", "precision|cross", "text", "hand",
        "unavailable|unavailiable", "vert", "horz", "dgn1", "dgn2", "move", "alternate", "link", "pin", "person"
    ];

    private const string Prefix = "CursorAssets/";
    private static readonly Assembly Assembly = typeof(Catalog).Assembly;

    public static Stream Open(string name) =>
        Assembly.GetManifestResourceStream(name) ?? throw new InvalidDataException($"Missing cursor resource {name}.");

    public static CursorPack[] Read()
    {
        return Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(name => (Resource: name, Relative: name[Prefix.Length..].Replace('\\', '/')))
            .GroupBy(item => item.Relative[..item.Relative.LastIndexOf('/')], StringComparer.OrdinalIgnoreCase)
            .Select(group => ReadPack(group.Key, group.Select(item => (item.Resource, Path.GetFileName(item.Relative)))))
            .OrderBy(pack => pack.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static CursorPack ReadPack(string id, IEnumerable<(string Resource, string Name)> entries)
    {
        var files = entries.ToArray();
        var assets = files
            .Where(file => Path.GetExtension(file.Name).ToLowerInvariant() is ".cur" or ".ani")
            .Select(file => new CursorAsset(file.Name, file.Resource))
            .ToDictionary(asset => asset.Name, StringComparer.OrdinalIgnoreCase);

        var roles = new Dictionary<string, CursorAsset>(StringComparer.OrdinalIgnoreCase);
        string title = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(id.Replace("_", " ").Replace("/", " · "));
        using var reader = new StreamReader(Open(files.Single(file => Path.GetExtension(file.Name).Equals(".inf", StringComparison.OrdinalIgnoreCase)).Resource));
        string[] lines = reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries);
        var strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool inStrings = false;
        foreach (string line in lines)
        {
            if (line.StartsWith('['))
                inStrings = line.Equals("[Strings]", StringComparison.OrdinalIgnoreCase);
            if (!inStrings || line.StartsWith(';'))
                continue;
            int separator = line.IndexOf('=');
            if (separator >= 0)
                strings[line[..separator].Trim()] = line[(separator + 1)..].Trim().Trim('"');
        }

        string scheme = lines.Single(line => line.StartsWith("HKCU,\"Control Panel\\Cursors\\Schemes\"", StringComparison.OrdinalIgnoreCase));
        var tokens = Regex.Matches(scheme, @"\\%([^%]+)%")
            .Select(match => match.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < RoleKeys.Length; i++)
        {
            string? token = RoleTokens[i].Split('|').FirstOrDefault(tokens.Contains);
            if (token is not null && strings.TryGetValue(token, out string? filename) && assets.TryGetValue(filename, out var asset))
                roles.Add(RoleKeys[i], asset);
            else if (i < 15 || token is not null)
                throw new InvalidDataException($"{id} is missing the cursor for {RoleLabels[i]}.");
        }

        var ordered = RoleKeys.Where(roles.ContainsKey).Select(role => roles[role]);
        return new CursorPack(id, title, strings.GetValueOrDefault("SCHEME_NAME", title),
            ordered.Concat(assets.Values.OrderBy(asset => asset.Name)).Distinct().ToArray(), roles);
    }
}
