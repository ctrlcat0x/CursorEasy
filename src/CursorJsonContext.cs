using System.Text.Json.Serialization;

namespace CursorEasy;

[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(WindowsScheme.Backup))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(byte[]))]
internal partial class CursorJsonContext : JsonSerializerContext
{
}
