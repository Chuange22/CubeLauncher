// 端到端安装冒烟：真实下载一个原版 1.21.8 到 artifacts/e2e
// dotnet fsi build/e2e-install.fsx
#r "E:/高中作业/CubeLauncher/src/CubeLauncher.Core/bin/Debug/net8.0/CubeLauncher.Core.dll"
open System
open System.IO
open System.Net.Http
open System.Threading
open CubeLauncher.Core

let root = "E:/高中作业/CubeLauncher/artifacts/e2e"
let versionId = "1.21.8"
let http = new HttpClient()
http.Timeout <- TimeSpan.FromSeconds(120)
http.DefaultRequestHeaders.Add("User-Agent", "CubeLauncher-Smoke/0.1")

let step msg = printfn "[%s] %s" (DateTime.Now.ToString("HH:mm:ss")) msg

task {
    let ct = CancellationToken.None
    let mojang = MojangApi(http)
    step "fetch manifest"
    let! manifest = mojang.GetManifestAsync(null, ct)
    let entry = manifest.Versions |> Seq.find (fun v -> v.Id = versionId)
    let! vjson = mojang.GetVersionJsonAsync(entry.Url, ct)
    let ctx = PlatformContext.Current()
    let libsRoot = Path.Combine(root, "libraries")
    let resolver = VersionResolver(ctx, libsRoot)
    let libs = resolver.ResolveLibraries(vjson)
    step (sprintf "resolved %d libs (%d natives)" libs.Count (libs |> Seq.filter (fun l -> l.IsNative) |> Seq.length))

    let items = ResizeArray<DownloadItem>()
    let clientJar = Path.Combine(root, "versions", versionId, versionId + ".jar")
    let client = vjson.Downloads.Client
    items.Add(DownloadItem("client.jar", MirrorUrls.Candidates(client.Url, false, MirrorUrls.DefaultMirrorBase), clientJar, client.Sha1, client.Size))
    for lib in libs do
        items.Add(DownloadItem(Path.GetFileName(lib.LocalPath), MirrorUrls.Candidates(lib.Artifact.Url, false, MirrorUrls.DefaultMirrorBase), lib.LocalPath, lib.Artifact.Sha1, lib.Artifact.Size))

    // 资源索引 + 全部对象
    let! indexJson = mojang.FetchTextWithPolicyAsync(vjson.AssetIndex.Url, ct)
    let indexDir = Path.Combine(root, "assets", "indexes")
    Directory.CreateDirectory(indexDir) |> ignore
    File.WriteAllText(Path.Combine(indexDir, vjson.AssetIndex.Id + ".json"), indexJson)
    let assetIndex = JsonDefaults.Deserialize<AssetIndex>(indexJson)
    step (sprintf "asset objects: %d" assetIndex.Objects.Count)
    for KeyValue(name, obj) in assetIndex.Objects do
        let sub = obj.Hash.Substring(0, 2)
        items.Add(DownloadItem(name, MirrorUrls.Candidates(sprintf "https://resources.download.minecraft.net/%s/%s" sub obj.Hash, false, MirrorUrls.DefaultMirrorBase), Path.Combine(root, "assets", "objects", sub, obj.Hash), obj.Hash, obj.Size))

    step (sprintf "downloading %d files..." items.Count)
    let queue = DownloadQueue(http, 8, 3)
    let mutable lastPrint = 0
    let progress = Progress<DownloadProgress>(fun p ->
        if p.CompletedItems - lastPrint >= 400 then
            lastPrint <- p.CompletedItems
            printfn "  ...%d/%d (%.1f MB/s, current %s)" p.CompletedItems p.TotalItems (p.BytesPerSecond / 1048576.0) p.DisplayName)
    let sw = Diagnostics.Stopwatch.StartNew()
    let! failures = queue.RunAsync(items.ToArray(), progress, ct)
    sw.Stop()
    step (sprintf "done in %O, failures=%d" sw.Elapsed failures.Count)
    for struct (item, err) in failures |> Seq.truncate 5 do printfn "  FAIL %s: %s" item.DisplayName err

    // 校验关键文件
    let! hash = HashUtil.Sha1OfFileAsync(clientJar, ct)
    printfn "client.jar sha1 ok: %b" (String.Equals(hash, client.Sha1, StringComparison.OrdinalIgnoreCase))
    let cp = resolver.BuildClasspath(libs, clientJar)
    printfn "classpath entries ok: %b, sep=%s" (cp.Contains(Path.PathSeparator.ToString())) ctx.ClasspathSeparatorChar
    let jvmVars = readOnlyDict ["natives_directory", Path.Combine(root, "natives"); "classpath", cp; "classpath_separator", ctx.ClasspathSeparatorChar]
    let jvm = VersionResolver.ExpandArguments(vjson, ArgumentSetPart.Jvm, ctx, jvmVars, null)
    printfn "jvm args: %d, has library.path=%b" jvm.Count (jvm |> Seq.exists (fun a -> a.Contains("java.library.path")))
    return (if failures.Count = 0 then 0 else 1)
} |> fun t -> t.Wait(); t.Result
