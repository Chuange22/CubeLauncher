using System.Text.Json;
using System.Text.Json.Serialization;

namespace CubeLauncher.Core;

// ---------- Mojang version manifest (version_manifest_v2) ----------

public sealed class VersionManifest
{
    [JsonPropertyName("latest")] public ManifestLatest Latest { get; set; } = new();
    [JsonPropertyName("versions")] public List<ManifestVersion> Versions { get; set; } = new();
}

public sealed class ManifestLatest
{
    [JsonPropertyName("release")] public string Release { get; set; } = "";
    [JsonPropertyName("snapshot")] public string Snapshot { get; set; } = "";
}

public sealed class ManifestVersion
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "release";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("time")] public string Time { get; set; } = "";
    [JsonPropertyName("releaseTime")] public string ReleaseTime { get; set; } = "";
    [JsonPropertyName("sha1")] public string Sha1 { get; set; } = "";
}

// ---------- version json (client/version descriptor) ----------

public sealed class VersionJson
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("inheritsFrom")] public string? InheritsFrom { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("mainClass")] public string? MainClass { get; set; }
    [JsonPropertyName("minecraftArguments")] public string? MinecraftArguments { get; set; }
    [JsonPropertyName("arguments")] public ArgumentSet? Arguments { get; set; }
    [JsonPropertyName("libraries")] public List<Library>? Libraries { get; set; }
    [JsonPropertyName("downloads")] public VersionDownloads? Downloads { get; set; }
    [JsonPropertyName("assetIndex")] public AssetIndexRef? AssetIndex { get; set; }
    [JsonPropertyName("assets")] public string? Assets { get; set; }
    [JsonPropertyName("javaVersion")] public JavaVersionInfo? JavaVersion { get; set; }
    [JsonPropertyName("minimumLauncherVersion")] public int? MinimumLauncherVersion { get; set; }
    [JsonPropertyName("releaseTime")] public string? ReleaseTime { get; set; }
    [JsonPropertyName("time")] public string? Time { get; set; }
    // Marker written by this launcher when an instance is fully installed.
    // Absent marker on a loader-provided json is ignored; we track install
    // state separately in instance.json. This field is only informational.
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class ArgumentSet
{
    [JsonPropertyName("game")] public List<JsonElement> Game { get; set; } = new();
    [JsonPropertyName("jvm")] public List<JsonElement> Jvm { get; set; } = new();
}

public sealed class VersionDownloads
{
    [JsonPropertyName("client")] public DownloadArtifact? Client { get; set; }
    [JsonPropertyName("server")] public DownloadArtifact? Server { get; set; }
    // Fabric/Forge profiles may map additional arbitrary entries.
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class DownloadArtifact
{
    [JsonPropertyName("sha1")] public string? Sha1 { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("path")] public string? Path { get; set; }
}

public sealed class AssetIndexRef
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("sha1")] public string? Sha1 { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("totalSize")] public long TotalSize { get; set; }
    [JsonPropertyName("url")] public string Url { get; set; } = "";
}

public sealed class JavaVersionInfo
{
    [JsonPropertyName("component")] public string Component { get; set; } = "";
    [JsonPropertyName("majorVersion")] public int MajorVersion { get; set; }
}

public sealed class Library
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("downloads")] public LibraryDownloads? Downloads { get; set; }
    [JsonPropertyName("rules")] public List<Rule>? Rules { get; set; }
    [JsonPropertyName("natives")] public Dictionary<string, string>? Natives { get; set; }
    [JsonPropertyName("extract")] public ExtractRule? Extract { get; set; }
    // Legacy maven repo base used when downloads are not enumerated.
    [JsonPropertyName("url")] public string? Url { get; set; }
}

public sealed class LibraryDownloads
{
    [JsonPropertyName("artifact")] public LibraryArtifact? Artifact { get; set; }
    [JsonPropertyName("classifiers")] public Dictionary<string, LibraryArtifact>? Classifiers { get; set; }
}

public sealed class LibraryArtifact
{
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("sha1")] public string? Sha1 { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("url")] public string Url { get; set; } = "";
}

public sealed class ExtractRule
{
    [JsonPropertyName("exclude")] public List<string>? Exclude { get; set; }
}

public sealed class Rule
{
    [JsonPropertyName("action")] public string Action { get; set; } = "allow";
    [JsonPropertyName("os")] public OsCondition? Os { get; set; }
    [JsonPropertyName("features")] public Dictionary<string, bool>? Features { get; set; }
}

public sealed class OsCondition
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("arch")] public string? Arch { get; set; }
    [JsonPropertyName("version")] public string? Version { get; set; }
}

// ---------- asset index ----------

public sealed class AssetIndex
{
    [JsonPropertyName("objects")] public Dictionary<string, AssetObject> Objects { get; set; } = new();
}

public sealed class AssetObject
{
    [JsonPropertyName("hash")] public string Hash { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
}

// ---------- accounts ----------

public sealed class MinecraftAccount
{
    /// <summary>Stable local id for the account list entry.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Username { get; set; } = "";
    public string Uuid { get; set; } = "";
    /// <summary>Short-lived Minecraft access token. Never persisted in plain json on disk.</summary>
    [JsonIgnore] public string AccessToken { get; set; } = "";
    public DateTimeOffset TokenExpiresAt { get; set; }
    /// <summary>Set after a successful ownership-verified login; gates offline launch.</summary>
    public bool OwnershipVerified { get; set; }
    /// <summary>离线账号：只有昵称和离线 UUID，没有任何凭据，不能进正版服务器。</summary>
    public bool IsOffline { get; set; }
    public DateTimeOffset? LastValidatedAt { get; set; }
}

// Microsoft identity platform device code flow responses.

public sealed class DeviceCodeResponse
{
    [JsonPropertyName("device_code")] public string DeviceCode { get; set; } = "";
    [JsonPropertyName("user_code")] public string UserCode { get; set; } = "";
    [JsonPropertyName("verification_uri")] public string VerificationUri { get; set; } = "";
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
    [JsonPropertyName("interval")] public int Interval { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
}

public sealed class TokenResponse
{
    [JsonPropertyName("token_type")] public string? TokenType { get; set; }
    [JsonPropertyName("scope")] public string? Scope { get; set; }
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
    [JsonPropertyName("ext_expires_in")] public int ExtExpiresIn { get; set; }
    [JsonPropertyName("access_token")] public string AccessToken { get; set; } = "";
    [JsonPropertyName("refresh_token")] public string? RefreshToken { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("error_description")] public string? ErrorDescription { get; set; }
}

public sealed class XboxResponse
{
    [JsonPropertyName("Token")] public string Token { get; set; } = "";
    [JsonPropertyName("DisplayClaims")] public JsonElement DisplayClaims { get; set; }
}

public sealed class MinecraftLoginResponse
{
    [JsonPropertyName("username")] public string Username { get; set; } = "";
    [JsonPropertyName("access_token")] public string AccessToken { get; set; } = "";
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
}

public sealed class EntitlementsResponse
{
    [JsonPropertyName("items")] public List<EntitlementItem> Items { get; set; } = new();
}

public sealed class EntitlementItem
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
}

public sealed class MinecraftProfileResponse
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
}

// ---------- Modrinth ----------

public sealed class ModrinthSearchResponse
{
    [JsonPropertyName("hits")] public List<ModrinthHit> Hits { get; set; } = new();
    [JsonPropertyName("total_hits")] public int TotalHits { get; set; }
}

public sealed class ModrinthHit
{
    [JsonPropertyName("project_id")] public string ProjectId { get; set; } = "";
    [JsonPropertyName("slug")] public string Slug { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("categories")] public List<string> Categories { get; set; } = new();
    [JsonPropertyName("display_categories")] public List<string>? DisplayCategories { get; set; }
    [JsonPropertyName("downloads")] public int Downloads { get; set; }
    [JsonPropertyName("icon_url")] public string? IconUrl { get; set; }
    [JsonPropertyName("date_modified")] public string DateModified { get; set; } = "";
    [JsonPropertyName("versions")] public List<string> GameVersions { get; set; } = new();
    [JsonPropertyName("project_type")] public string ProjectType { get; set; } = "";
}

public sealed class ModrinthProjectBrief
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("slug")] public string Slug { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
}

public sealed class ModrinthVersion
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("project_id")] public string ProjectId { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("version_number")] public string VersionNumber { get; set; } = "";
    [JsonPropertyName("game_versions")] public List<string> GameVersions { get; set; } = new();
    [JsonPropertyName("loaders")] public List<string> Loaders { get; set; } = new();
    [JsonPropertyName("version_type")] public string VersionType { get; set; } = "release";
    [JsonPropertyName("date_published")] public string DatePublished { get; set; } = "";
    [JsonPropertyName("files")] public List<ModrinthFile> Files { get; set; } = new();
    [JsonPropertyName("dependencies")] public List<ModrinthDependency>? Dependencies { get; set; }
}

public sealed class ModrinthFile
{
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("filename")] public string Filename { get; set; } = "";
    [JsonPropertyName("primary")] public bool Primary { get; set; }
    [JsonPropertyName("hashes")] public Dictionary<string, string> Hashes { get; set; } = new();
    [JsonPropertyName("size")] public long Size { get; set; }
}

public sealed class ModrinthDependency
{
    [JsonPropertyName("version_id")] public string? VersionId { get; set; }
    [JsonPropertyName("project_id")] public string? ProjectId { get; set; }
    [JsonPropertyName("dependency_type")] public string DependencyType { get; set; } = "required";
}

// Fabric/Quilt meta (identical schema for our needs).

public sealed class LoaderMetaEntry
{
    [JsonPropertyName("separator")] public string? Separator { get; set; }
    [JsonPropertyName("build")] public int Build { get; set; }
    [JsonPropertyName("maven")] public string Maven { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("stable")] public bool Stable { get; set; }
}

// ---------- Unified community project model ----------

public enum ProjectKind { Mod, Modpack, ResourcePack, Shader, Datapack }
public enum ProjectSource { Modrinth, CurseForge }

public sealed class CommunityProject
{
    public string Id { get; set; } = "";
    /// <summary>URL slug on the source site; used for the "open on website" fallback link.</summary>
    public string Slug { get; set; } = "";
    public ProjectSource Source { get; set; }
    public ProjectKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? IconUrl { get; set; }
    public List<string> GameVersions { get; set; } = new();
    public List<string> Loaders { get; set; } = new();
    public long Downloads { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
