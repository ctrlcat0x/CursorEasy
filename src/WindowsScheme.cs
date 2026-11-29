using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Win32;

namespace CursorEasy;

internal static class Preferences
{
    public static HashSet<string> Favourites() =>
        Read("favourites.json", CursorJsonContext.Default.StringArray)?.ToHashSet(StringComparer.OrdinalIgnoreCase)
        ?? new(StringComparer.OrdinalIgnoreCase);

    public static HashSet<string> ToggleFavourite(string id) => Locked(() =>
    {
        var favourites = Favourites();
        if (!favourites.Add(id))
            favourites.Remove(id);
        Write("favourites.json", favourites.Order().ToArray(), CursorJsonContext.Default.StringArray);
        return favourites;
    });

    public static T? Read<T>(string name, JsonTypeInfo<T> type)
    {
        string path = Path.Combine(Catalog.DataDirectory, name);
        return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), type) : default;
    }

    public static void Write<T>(string name, T value, JsonTypeInfo<T> type)
    {
        Directory.CreateDirectory(Catalog.DataDirectory);
        string path = Path.Combine(Catalog.DataDirectory, name);
        string temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, type));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static T Locked<T>(Func<T> operation)
    {
        using var mutex = new Mutex(false, "Local\\CursorEasy.Preferences");
        try
        {
            try
            {
                mutex.WaitOne();
            }
            catch (AbandonedMutexException)
            {
                // An interrupted writer released the lock. Files are committed with atomic moves.
            }
            return operation();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }
}

internal static class WindowsScheme
{
    private const string CursorKey = @"Control Panel\Cursors";
    private const string BackupFile = "previous-scheme.json";
    private const string SchemePrefix = "CursorEasy · ";
    private static readonly string[] ValueNames = ["", "Scheme Source", .. Catalog.RoleKeys];

    public sealed record SavedValue(string Name, RegistryValueKind Kind, JsonElement Data);
    public sealed record Backup(SavedValue[] Values);

    public static string? CurrentName()
    {
        using var key = Registry.CurrentUser.OpenSubKey(CursorKey);
        string? scheme = key?.GetValue("") as string;
        if (scheme?.StartsWith(SchemePrefix, StringComparison.Ordinal) != true)
            return null;
        return scheme[SchemePrefix.Length..] switch
        {
            "Noelle Cursor" => "Noelle",
            "Wanderer Cursor" => "Wanderer",
            var name => name
        };
    }

    public static bool CanRestore() => CurrentName() is not null &&
        File.Exists(Path.Combine(Catalog.DataDirectory, BackupFile));

    public static void Apply(CursorPack pack)
    {
        var paths = Catalog.RoleKeys.Select(role => pack.Roles.GetValueOrDefault(role)?.PathOnDisk ?? "").ToArray();
        Preferences.Locked(() =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(CursorKey);
            using var schemes = key.CreateSubKey("Schemes");
            string name = SchemePrefix + pack.Name;
            var previous = Capture(key);
            object? oldEntry = schemes.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            RegistryValueKind oldKind = oldEntry is null ? RegistryValueKind.None : schemes.GetValueKind(name);
            if (!CanRestore())
                Preferences.Write(BackupFile, previous, CursorJsonContext.Default.Backup);

            try
            {
                schemes.SetValue(name, string.Join(',', paths), RegistryValueKind.String);
                key.SetValue("", name, RegistryValueKind.String);
                key.SetValue("Scheme Source", 1, RegistryValueKind.DWord);
                for (int i = 0; i < Catalog.RoleKeys.Length; i++)
                    key.SetValue(Catalog.RoleKeys[i], paths[i], RegistryValueKind.ExpandString);
                Reload();
            }
            catch
            {
                Write(key, previous);
                if (oldEntry is null)
                    schemes.DeleteValue(name, false);
                else
                    schemes.SetValue(name, oldEntry, oldKind);
                SystemParametersInfo(0x0057, 0, 0, 0);
                throw;
            }
            return true;
        });
    }

    public static void Restore() => Preferences.Locked(() =>
    {
        if (!CanRestore())
            return false;

        using var key = Registry.CurrentUser.CreateSubKey(CursorKey);
        var current = Capture(key);
        var previous = Preferences.Read(BackupFile, CursorJsonContext.Default.Backup)
            ?? throw new InvalidDataException("The previous scheme could not be read.");
        try
        {
            Write(key, previous);
            Reload();
        }
        catch
        {
            Write(key, current);
            SystemParametersInfo(0x0057, 0, 0, 0);
            throw;
        }
        return true;
    });

    private static Backup Capture(RegistryKey key)
    {
        var values = new List<SavedValue>();
        foreach (string name in ValueNames)
        {
            object? value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is not null)
                values.Add(new(name, key.GetValueKind(name), SerializeRegistryValue(value)));
        }
        return new(values.ToArray());
    }

    private static JsonElement SerializeRegistryValue(object value) => value switch
    {
        string text => JsonSerializer.SerializeToElement(text, CursorJsonContext.Default.String),
        int number => JsonSerializer.SerializeToElement(number, CursorJsonContext.Default.Int32),
        long number => JsonSerializer.SerializeToElement(number, CursorJsonContext.Default.Int64),
        byte[] bytes => JsonSerializer.SerializeToElement(bytes, CursorJsonContext.Default.ByteArray),
        string[] strings => JsonSerializer.SerializeToElement(strings, CursorJsonContext.Default.StringArray),
        _ => throw new InvalidDataException("The cursor scheme contains an unsupported registry value.")
    };

    private static void Write(RegistryKey key, Backup snapshot)
    {
        var values = snapshot.Values.ToDictionary(value => value.Name, StringComparer.OrdinalIgnoreCase);
        foreach (string name in ValueNames)
        {
            if (!values.TryGetValue(name, out SavedValue? value))
            {
                key.DeleteValue(name, false);
                continue;
            }

            object data = value.Kind switch
            {
                RegistryValueKind.DWord => value.Data.GetInt32(),
                RegistryValueKind.QWord => value.Data.GetInt64(),
                RegistryValueKind.Binary or RegistryValueKind.None => value.Data.GetBytesFromBase64(),
                RegistryValueKind.MultiString => value.Data.Deserialize(CursorJsonContext.Default.StringArray)!,
                _ => value.Data.GetString()!
            };
            key.SetValue(name, data, value.Kind);
        }
    }

    private static void Reload()
    {
        if (!SystemParametersInfo(0x0057, 0, 0, 2))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not reload its cursors.");
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, nint data, uint flags);
}
