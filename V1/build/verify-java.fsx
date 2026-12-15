// 验证 Temurin 下载（Adoptium 公开 API）+ JavaDiscovery 探测
// dotnet fsi build/verify-java.fsx
#r "E:/高中作业/CubeLauncher/src/CubeLauncher.Core/bin/Debug/net8.0/CubeLauncher.Core.dll"
#r "E:/高中作业/CubeLauncher/src/CubeLauncher.Platform/bin/Debug/net8.0/CubeLauncher.Platform.dll"
open System
open System.IO
open System.Net.Http
open System.Threading
open CubeLauncher.Core
open CubeLauncher.Platform

let http = new HttpClient()
http.Timeout <- TimeSpan.FromMinutes(10)
http.DefaultRequestHeaders.Add("User-Agent", "CubeLauncher-Smoke/0.1")

task {
    let ct = CancellationToken.None
    let os = if OperatingSystem.IsWindows() then "windows" else "mac"
    let arch = if Runtime.InteropServices.RuntimeInformation.ProcessArchitecture = Runtime.InteropServices.Architecture.Arm64 then "aarch64" else "x64"
    let url = sprintf "https://api.adoptium.net/v3/binary/latest/21/ga/%s/%s/jre/hotspot/normal/eclipse" os arch
    printfn "Temurin API url: %s" url
    let dest = "E:/高中作业/CubeLauncher/artifacts/java"
    Directory.CreateDirectory(dest) |> ignore
    let zipPath = Path.Combine(dest, "temurin-21.zip")
    let queue = DownloadQueue(http, 2, 3)
    let! fails = queue.RunAsync([| DownloadItem("temurin-21", [| url |], zipPath) |], null, ct)
    if fails.Count > 0 then printfn "!! download failed: %A" fails
    let extractDir = Path.Combine(dest, "temurin-21")
    if Directory.Exists(extractDir) then Directory.Delete(extractDir, true)
    Compression.ZipFile.ExtractToDirectory(zipPath, extractDir)
    printfn "extracted to %s" extractDir
    let exeName = if OperatingSystem.IsWindows() then "javaw.exe" else "java"
    let javaExe =
        Directory.GetFiles(extractDir, exeName, SearchOption.AllDirectories)
        |> Array.tryFind (fun p -> p.Replace('\\', '/').Contains("/bin/"))
    match javaExe with
    | None -> printfn "!! no javaw found"; return 1
    | Some exe ->
        printfn "javaw: %s" exe
        let! probe = JavaDiscovery.ProbeAsync(exe, ct)
        match probe with
        | null -> printfn "!! probe failed"; return 1
        | p ->
            printfn "probe ok: major=%d arch=%s is64=%b" p.MajorVersion p.Arch p.Is64Bit
            return (if p.MajorVersion >= 21 then 0 else 1)
} |> fun t -> t.Wait(); t.Result
