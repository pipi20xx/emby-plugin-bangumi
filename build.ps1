# 手动构建 Emby 插件，并把 DLL 归档到 releases\<版本号>\ 目录。
#
# 用法：
#   .\build.ps1
#   .\build.ps1 -Configuration Debug
#
# 版本号取自 Directory.Build.props 的 <Version>，产物复制到：
#   releases\<版本号>\Emby.Plugin.Bangumi.dll

param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$propsPath = Join-Path $root "Directory.Build.props"
$project = Join-Path $root "Emby.Plugin.Bangumi\Emby.Plugin.Bangumi.csproj"

# 从 Directory.Build.props 读取 <Version>
$version = $null
if (Test-Path $propsPath) {
    $content = Get-Content $propsPath -Raw
    if ($content -match '<Version>([^<]+)</Version>') {
        $version = $Matches[1].Trim()
    }
}
if (-not $version) {
    throw "无法从 Directory.Build.props 读取 <Version>"
}

# 定位 dotnet
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet -or -not (Test-Path $dotnet)) {
    $dotnet = Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
}
if (-not (Test-Path $dotnet)) {
    throw "找不到 dotnet，请先安装 .NET SDK"
}

Write-Host "版本号: $version"
Write-Host "编译配置: $Configuration"
Write-Host "正在编译..."
& $dotnet build $project --configuration $Configuration --nologo
if ($LASTEXITCODE -ne 0) {
    throw "编译失败"
}

# 查找编译产物
$builtDll = Join-Path $root "Emby.Plugin.Bangumi\bin\$Configuration\net6.0\Emby.Plugin.Bangumi.dll"
if (-not (Test-Path $builtDll)) {
    throw "找不到编译产物: $builtDll"
}

# 归档到 releases\<版本号>\
$releaseDir = Join-Path $root "releases\$version"
New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
$target = Join-Path $releaseDir "Emby.Plugin.Bangumi.dll"
Copy-Item -Path $builtDll -Destination $target -Force

$actualVersion = (Get-Item $target).VersionInfo.FileVersion

# Generate root version.json for plugin online update (raw read, no GitHub API rate limit)
$manifestJson = '{"version":"' + $version + '","dll":"releases/' + $version + '/Emby.Plugin.Bangumi.dll"}'
$manifestPath = Join-Path $root "version.json"
Set-Content -Path $manifestPath -Value $manifestJson -Encoding UTF8
Write-Host "Updated manifest: $manifestPath"

Write-Host ""
Write-Host "完成: $target"
Write-Host "DLL 版本: $actualVersion"
