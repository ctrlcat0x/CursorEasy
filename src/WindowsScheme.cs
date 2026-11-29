using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace CursorEasy;

internal static class Preferences
{
    public static HashSet<string> Favourites() =>
        Read<string[]>("favourites.json")?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new(StringComparer.OrdinalIgnoreCase);

    public static HashSet<string> ToggleFavourite(string id) => Locked(() =>
    {
        var favourites = Favourites();
        if (!favourites.Add(id))
            favourites.Remove(id);
        Write("favourites.json", favourites.Order().ToArray());
        return favourites;
    });

    public static T? Read<T>(string name)
    {
        string path = Path.Combine(Catalog.DataDirectory, name);
        return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : default;
    }

    public static void Write<T>(string name, T value)
    {
        Directory.CreateDirectory(Catalog.DataDirectory);
        string path = Path.Combine(Catalog.DataDirectory, name);
        string temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value));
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
        return scheme?.StartsWith(SchemePrefix, StringComparison.Ordinal) == true ? scheme[SchemePrefix.Length..] : null;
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
                Preferences.Write(BackupFile, previous);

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
        var previous = Preferences.Read<Backup>(BackupFile) ?? throw new InvalidDataException("The previous scheme could not be read.");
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
                values.Add(new(name, key.GetValueKind(name), JsonSerializer.SerializeToElement(value)));
        }
        return new(values.ToArray());
    }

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
                RegistryValueKind.MultiString => value.Data.Deserialize<string[]>()!,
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
