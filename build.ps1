param([string] $Output = (Join-Path $PSScriptRoot 'PocketNotes.exe'))

$ErrorActionPreference = 'Stop'

$source = Join-Path $PSScriptRoot 'source'
if (!(Test-Path -LiteralPath $source -PathType Container)) {
    $source = $PSScriptRoot
}
$files = @(Get-ChildItem -LiteralPath $source -File -Filter '*.cs' | Select-Object -ExpandProperty FullName)
if ($files.Count -eq 0) {
    throw "在「$source」中未找到 .cs 源文件。请先完整解压源码。"
}

$manifest = Join-Path $source 'PocketNotes.manifest'
$icon = Join-Path $source 'PocketNotes.ico'
$galaxyIcon = Join-Path $source 'PocketNotes.Galaxy.ico'
$galaxyAnimation = Join-Path $source 'PocketNotes.Galaxy.frames.zip'
$localization = Join-Path $source 'PocketNotes.Localization.tsv'
$missingResources = @(($manifest, $icon, $galaxyIcon, $galaxyAnimation, $localization) | Where-Object { !(Test-Path -LiteralPath $_ -PathType Leaf) })
if ($missingResources.Count -gt 0) {
    throw ('缺少构建资源。请从源码包恢复以下文件：' + [Environment]::NewLine + ($missingResources -join [Environment]::NewLine))
}

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw "找不到 Windows 的 .NET Framework C# 编译器「$compiler」。请检查 .NET Framework 安装。"
}

$systemDirectory = 'System32'
if ([Environment]::Is64BitOperatingSystem -and ![Environment]::Is64BitProcess) {
    $systemDirectory = 'Sysnative'
}
$metadata = Join-Path $env:WINDIR "$systemDirectory\WinMetadata"
if (!(Test-Path -LiteralPath $metadata -PathType Container)) {
    throw "找不到 Windows OCR 构建需要的 WinRT 元数据目录「$metadata」。请在包含 WinMetadata 的 Windows 10/11 系统上构建。"
}
$ocrFiles = 'Foundation', 'Globalization', 'Graphics', 'Media', 'Storage' | ForEach-Object {
    Join-Path $metadata "Windows.$_.winmd"
}
$missingMetadata = @($ocrFiles | Where-Object { !(Test-Path -LiteralPath $_ -PathType Leaf) })
if ($missingMetadata.Count -gt 0) {
    throw ('Windows OCR 构建缺少以下 WinRT 元数据文件：' + [Environment]::NewLine + ($missingMetadata -join [Environment]::NewLine))
}
$ocrReferences = $ocrFiles | ForEach-Object { "/r:$_" }

# The legacy compiler needs this facade to resolve the Windows Runtime metadata.
$runtimeCandidates = @(
    Join-Path $framework 'System.Runtime.dll'
    Join-Path $framework 'Facades\System.Runtime.dll'
    Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\System.Runtime.dll'
)
$programFiles = [Environment]::GetFolderPath('ProgramFilesX86')
if (!$programFiles) { $programFiles = [Environment]::GetFolderPath('ProgramFiles') }
if ($programFiles) {
    $referenceRoot = Join-Path $programFiles 'Reference Assemblies\Microsoft\Framework\.NETFramework'
    $runtimeCandidates += Join-Path $referenceRoot 'v4.8.1\Facades\System.Runtime.dll'
    $runtimeCandidates += Join-Path $referenceRoot 'v4.8\Facades\System.Runtime.dll'
}
$runtime = $runtimeCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (!$runtime) {
    throw '找不到 Windows Runtime 构建需要的 System.Runtime.dll。请检查 .NET Framework 安装，或安装 .NET Framework 4.8 开发人员包。'
}
$runtimeProjection = $runtimeCandidates | ForEach-Object {
    Join-Path (Split-Path -Parent $_) 'System.Runtime.WindowsRuntime.dll'
} | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (!$runtimeProjection) {
    throw '找不到 OCR 定位需要的 System.Runtime.WindowsRuntime.dll。请检查 .NET Framework 安装。'
}

& $compiler /nologo /target:winexe /optimize+ /define:TRACE /langversion:5 /codepage:65001 "/win32manifest:$manifest" "/out:$Output" `
    "/win32icon:$icon" "/resource:$icon,PocketNotes.App.ico" `
    "/resource:$galaxyIcon,PocketNotes.Galaxy.ico" "/resource:$galaxyAnimation,PocketNotes.Galaxy.frames.zip" `
    "/resource:$localization,PocketNotes.Localization.tsv" `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
    /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Security.dll `
    "/r:$runtime" "/r:$runtimeProjection" $ocrReferences $files
if ($LASTEXITCODE -ne 0) {
    throw "编译失败，退出码为 $LASTEXITCODE。请查看上面的编译器输出。"
}
Write-Host "已生成 $Output"
