using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CursorEasy;

internal sealed record CursorPack(string Id, string Name, string Category, string SourceName, CursorAsset[] Assets,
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
        "pointer", "help", "working|work", "busy", "precision|cross", "text", "hand|handwriting",
        "unavailable|unavailiable", "vert", "horz", "dgn1|dng1", "dgn2|dng2", "move", "alternate", "link", "pin|loc", "person"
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
            .SelectMany(group => ReadPacks(group.Key, group.Select(item => (item.Resource, Path.GetFileName(item.Relative))).ToArray()))
            .OrderBy(pack => pack.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static IEnumerable<CursorPack> ReadPacks(string directory, (string Resource, string Name)[] files)
    {
        int separator = directory.IndexOf('/');
        if (separator < 0)
            throw new InvalidDataException($"{directory} is missing a category folder.");

        string category = directory[..separator];
        if (category == "ZZZ")
            category = "Zenless Zone Zero";
        string packPath = directory[(separator + 1)..];
        // Keep existing IDs when folders move or display names change.
        string id = packPath switch
        {
            "Noelle" => "Noelle Cursor",
            "Wanderer" => "Wanderer Cursor",
            _ => packPath
        };
        string title = packPath switch
        {
            "Skyrim/Skyrimouses" => "Skyrim",
            "Skyrim/SmallSkyrim" => "Skyrim · Small",
            "fleurdelys" => "Fleur de Lys",
            "jinshi" => "Jinhsi",
            "McLaren F1" => "McLaren F1",
            "macOS dark" => "macOS Dark",
            "macOS light" => "macOS Light",
            "firefly/CursorsNoSam" => "Firefly · No SAM",
            "firefly/CursorsWithSam" => "Firefly · With SAM",
            "herta" => "The Herta",
            "march-7th" => "March 7th",
            "silver-wolf" => "Silver Wolf",
            "ju-fufu" => "Ju Fufu",
            "miyabi" => "Hoshimi Miyabi",
            "ukinami" => "Yuzuha",
            "ye-shunguang" => "Ye Shunguang",
            "zhu-yuan/ZhuYuan（blue）" => "Zhu Yuan · Blue",
            "zhu-yuan/ZhuYuan（Red）" => "Zhu Yuan · Red",
            "zhu-yuan/ZhuYuan（White）" => "Zhu Yuan · White",
            "zhu-yuan/ZhuYuan（Yellow）" => "Zhu Yuan · Yellow",
            _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(packPath.Replace("_", " ").Replace("/", " · "))
        };
        var assets = files
            .Where(file => Path.GetExtension(file.Name).ToLowerInvariant() is ".cur" or ".ani")
            .Select(file => new CursorAsset(file.Name, file.Resource))
            .ToDictionary(asset => asset.Name, StringComparer.OrdinalIgnoreCase);

        var roleFile = files.SingleOrDefault(file => file.Name.Equals("roles.json", StringComparison.OrdinalIgnoreCase));
        if (roleFile.Resource is not null)
        {
            using var stream = Open(roleFile.Resource);
            var names = JsonSerializer.Deserialize(stream, CursorJsonContext.Default.DictionaryStringString)
                ?? throw new InvalidDataException($"Couldn't read the roles for {id}.");
            if (names.Keys.Any(key => !RoleKeys.Contains(key, StringComparer.Ordinal)))
                throw new InvalidDataException($"{id} has an unknown cursor role.");
            yield return CreatePack(id, title, category, title, names, assets, includeExtras: true);
            yield break;
        }

        var installers = files.Where(file => Path.GetExtension(file.Name).Equals(".inf", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.Name.Equals("install.inf", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (installers.Length == 0)
            throw new InvalidDataException($"{id} has no cursor scheme metadata.");

        for (int i = 0; i < installers.Length; i++)
        {
            var (sourceName, names) = ReadInstaller(id, installers[i].Resource);
            bool primary = i == 0;
            string variant = sourceName.Contains("LeftHanded", StringComparison.OrdinalIgnoreCase)
                ? "Left-handed"
                : Path.GetFileNameWithoutExtension(installers[i].Name);
            yield return CreatePack(primary ? id : $"{id}/{installers[i].Name}",
                primary ? title : $"{title} · {variant}", category, sourceName, names, assets, includeExtras: primary);
        }
    }

    private static (string SourceName, Dictionary<string, string> Roles) ReadInstaller(string id, string resource)
    {
        using var reader = new StreamReader(Open(resource));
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
        var roles = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < RoleKeys.Length; i++)
        {
            string role = RoleKeys[i];
            string? token = RoleTokens[i].Split('|').Append($"Cur{role}").FirstOrDefault(tokens.Contains);
            if (token is not null)
            {
                if (!strings.TryGetValue(token, out string? filename))
                    throw new InvalidDataException($"{id} is missing the filename for {RoleLabels[i]}.");
                roles.Add(role, filename);
            }
        }
        return (strings.GetValueOrDefault("SCHEME_NAME", id), roles);
    }

    public static string PreviewLabel(CursorPack pack, CursorAsset asset)
    {
        var labels = new List<string>();
        for (int i = 0; i < RoleKeys.Length; i++)
        {
            if (pack.Roles.GetValueOrDefault(RoleKeys[i]) == asset)
                labels.Add(RoleKeys[i] == "AppStarting" && pack.Roles.GetValueOrDefault("Wait") == asset
                    ? "Working" : RoleLabels[i]);
        }

        return labels.Count > 0
            ? string.Join(" / ", labels)
            : Regex.Replace(Path.GetFileNameWithoutExtension(asset.Name), @"^\d+-", "");
    }

    private static CursorPack CreatePack(string id, string title, string category, string sourceName,
        Dictionary<string, string> names, Dictionary<string, CursorAsset> assets, bool includeExtras)
    {
        var roles = new Dictionary<string, CursorAsset>(StringComparer.Ordinal);
        for (int i = 0; i < RoleKeys.Length; i++)
        {
            string role = RoleKeys[i];
            names.TryGetValue(role, out string? filename);
            if (filename == "" && i != 0)
                continue; // An empty mapping lets Windows use its default cursor for this role.
            if (filename is not null && assets.TryGetValue(filename, out var asset))
                roles.Add(role, asset);
            else if (i < 15 || filename is not null)
                throw new InvalidDataException($"{id} is missing the cursor for {RoleLabels[i]}.");
        }

        IEnumerable<CursorAsset> preview = roles.Values;
        if (includeExtras)
            preview = preview.Concat(assets.Values.OrderBy(asset => asset.Name));
        return new CursorPack(id, title, category, sourceName, preview.Distinct().ToArray(), roles);
    }
}
