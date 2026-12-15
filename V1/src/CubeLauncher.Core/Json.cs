using System.Text.Json;
using System.Text.Json.Serialization;

namespace CubeLauncher.Core;

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    public static T? Deserialize<T>(Stream stream) => JsonSerializer.Deserialize<T>(stream, Options);

    public static ValueTask<T?> DeserializeAsync<T>(Stream stream, CancellationToken ct = default) =>
        JsonSerializer.DeserializeAsync<T>(stream, Options, ct);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
}
