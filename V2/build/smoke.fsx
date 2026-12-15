// 运行时冒烟脚本：dotnet fsi build/smoke.fsx
#r "../src/CubeLauncher.Core/bin/Debug/net8.0/CubeLauncher.Core.dll"
open System
open System.Net.Http
open CubeLauncher.Core
open System.Threading

let http = new HttpClient()
http.DefaultRequestHeaders.Add("User-Agent", "CubeLauncher-Smoke/0.1")

task {
    // 1. Mojang 版本清单
    let mojang = MojangApi(http)
    let! manifest = mojang.GetManifestAsync(null, CancellationToken.None)
    printfn "manifest: latest release=%s snapshot=%s versions=%d" manifest.Latest.Release manifest.Latest.Snapshot manifest.Versions.Count

    // 2. 拉一个真实版本 json 并解析
    let v121 = manifest.Versions |> Seq.find (fun v -> v.Id = "1.21")
    let! vjson = mojang.GetVersionJsonAsync(v121.Url, CancellationToken.None)
    printfn "1.21 mainClass=%s libs=%d javaMajor=%d" vjson.MainClass vjson.Libraries.Count vjson.JavaVersion.MajorVersion

    // 3. 当前平台解析
    let ctx = PlatformContext.Current()
    let resolver = VersionResolver(ctx, "libs")
    let libs = resolver.ResolveLibraries(vjson)
    let natives = libs |> Seq.filter (fun l -> l.IsNative) |> Seq.length
    printfn "resolved libs=%d natives=%d os=%A sep=%s" libs.Count natives ctx.Os ctx.ClasspathSeparatorChar

    // 4. Modrinth 搜索
    let mr = ModrinthClient(http)
    let! hits = mr.SearchAsync(ProjectKind.Mod, "sodium", null, null, 3, 0, CancellationToken.None)
    for h in hits.Hits do printfn "modrinth hit: %s (%d downloads)" h.Title h.Downloads

    // 5. Fabric meta
    let! loaders = LoaderMetaClient.Fabric.GetLoaderVersionsAsync(http, "1.21", null, CancellationToken.None)
    printfn "fabric loaders for 1.21: %d, first=%s" loaders.Count loaders[0].Version
    return 0
} |> fun t -> t.Wait(); t.Result
