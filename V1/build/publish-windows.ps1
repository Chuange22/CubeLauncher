# CubeLauncher Windows 打包：单文件 exe + NSIS 安装包
# 用法: pwsh build/publish-windows.ps1 [-NSISPath "C:\Program Files (x86)\NSIS\makensis.exe"]
param(
    [string]$Configuration = "Release",
    [string]$NSISPath = "makensis.exe"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$out = Join-Path $root "artifacts\win-x64"

dotnet publish "$root\src\CubeLauncher.App\CubeLauncher.App.csproj" `
    -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:PublishReadyToRun=true -o $out
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# 生成 NSIS 脚本
$nsi = Join-Path $root "build\installer.nsi"
@"
!define APPNAME "CubeLauncher"
!define VERSION "0.1.0"
OutFile "$root\artifacts\CubeLauncher-Setup-`${VERSION}.exe"
InstallDir "`$PROGRAMFILES64\CubeLauncher"
RequestExecutionLevel admin
Page directory
Page instfiles
Section
    SetOutPath `$INSTDIR
    File /r "$out\*.*"
    CreateShortcut "`$DESKTOP\CubeLauncher.lnk" "`$INSTDIR\CubeLauncher.exe"
    WriteUninstaller "`$INSTDIR\Uninstall.exe"
SectionEnd
Section "Uninstall"
    Delete "`$DESKTOP\CubeLauncher.lnk"
    RMDir /r `$INSTDIR
SectionEnd
"@ | Set-Content -Encoding UTF8 $nsi

if (Get-Command $NSISPath -ErrorAction SilentlyContinue) {
    & $NSISPath $nsi
    Write-Host "安装包已生成到 artifacts\"
} else {
    Write-Host "未找到 makensis，已生成 NSIS 脚本: $nsi（安装 NSIS 后执行: makensis installer.nsi）"
}
