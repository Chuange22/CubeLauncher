using System.IO.Compression;
using System.Text.Json.Serialization;

namespace CubeLauncher.Core;

// ---------------- Modrinth .mrpack ----------------

public sealed class ModrinthPackIndex
{
    [JsonPropertyName("formatVersion")] public int FormatVersion { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("versionId")] public string? VersionId { get; set; }
    [JsonPropertyName("summary")] public string? Summary { get; set; }
    [JsonPropertyName("files")] public List<ModrinthPackFile> Files { get; set; } = new();
    [JsonPropertyName("dependencies")] public Dictionary<string, string> Dependencies { get; set; } = new();
}

public sealed class ModrinthPackFile
{
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("hashes")] public Dictionary<string, string> Hashes { get; set; } = new();
    [JsonPropertyName("downloads")] public List<string> Downloads { get; set; } = new();
    [JsonPropertyName("fileSize")] public long FileSize { get; set; }
    [JsonPropertyName("env")] public Dictionary<string, string>? Env { get; set; }
}

public sealed class ModrinthPackPlan
{
    public required ModrinthPackIndex Index { get; init; }
    /// <summary>(zip file, relative path) pairs for override files.</summary>
    public required List<(string EntryName, string RelativePath)> Overrides { get; init; }
    public required string MinecraftVersion { get; init; }
    public required (string Loader, string Version)? LoaderDep { get; init; }
}

public static class ModpackParser
{
    public static async Task<ModrinthPackPlan> ParseMrpackAsync(string mrpackPath, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(mrpackPath);
        var indexEntry = zip.GetEntry("modrinth.index.json")
            ?? throw new InvalidDataException("不是有效的 .mrpack（缺少 modrinth.index.json）");
        ModrinthPackIndex index;
        await using (var s = indexEntry.Open())
            index = await JsonDefaults.DeserializeAsync<ModrinthPackIndex>(s, ct)
                    ?? throw new InvalidDataException("modrinth.index.json 解析失败");

        if (!index.Dependencies.TryGetValue("minecraft", out var mc) || string.IsNullOrWhiteSpace(mc))
            throw new InvalidDataException("整合包缺少 Minecraft 版本信息。");

        (string, string)? loader = null;
        foreach (var key in new[] { "fabric-loader", "quilt-loader", "forge", "neoforge" })
        {
            if (index.Dependencies.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v))
            {
                var name = key switch
                {
                    "fabric-loader" => "Fabric",
                    "quilt-loader" => "Quilt",
                    "neoforge" => "NeoForge",
                    _ => "Forge",
                };
                loader = (name, v);
                break;
            }
        }

        var overrides = zip.Entries
            .Where(e => (e.FullName.StartsWith("overrides/") || e.FullName.StartsWith("client-overrides/"))
                        && e.Name.Length > 0)
            .Select(e => (e.FullName, e.FullName[(e.FullName.IndexOf('/') + 1)..]))
            .ToList();

        var clientFiles = index.Files
            .Where(f => f.Env is null ||
                        !f.Env.TryGetValue("client", out var req) || req != "unsupported")
            .ToList();

        return new ModrinthPackPlan
        {
            Index = new ModrinthPackIndex
            {
                FormatVersion = index.FormatVersion,
                Name = index.Name,
                VersionId = index.VersionId,
                Summary = index.Summary,
                Files = clientFiles,
                Dependencies = index.Dependencies,
            },
            Overrides = overrides,
            MinecraftVersion = mc,
            LoaderDep = loader,
        };
    }

    public static void ExtractOverride(string zipPath, string entryName, string destination)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.GetEntry(entryName) ?? throw new FileNotFoundException(entryName);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        entry.ExtractToFile(destination, overwrite: true);
    }
}
