param([string]$OutputFolder = 'build')
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '需要 Windows 上的 .NET Framework 4.x。' }
$out = Join-Path $PSScriptRoot $OutputFolder
$null = New-Item -ItemType Directory -Path $out -Force
$packageCache = Join-Path $PSScriptRoot 'build'
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Get-PackageFiles($id, $version, $sha256, $files) {
    $name = "$id.$version.nupkg"
    $archive = Join-Path $packageCache $name
    if (-not (Test-Path -LiteralPath $archive)) {
        Invoke-WebRequest -Uri "https://api.nuget.org/v3-flatcontainer/$id/$version/$name" -OutFile $archive -TimeoutSec 40
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $sha256) { throw "Unexpected package checksum: $name" }
    $zip = [System.IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($file in $files) {
            $entry = $zip.GetEntry($file)
            if (-not $entry) { throw "Missing package file: $file" }
            $target = Join-Path $out ([IO.Path]::GetFileName($file))
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
            if ($file.StartsWith('lib/')) { "/reference:$target" }
        }
    } finally { $zip.Dispose() }
}
$packages = @(
    Get-PackageFiles 'naudio.core' '2.2.1' '794645DBFD30E4880663D52D9D9224D55C301FA54228FF623C95D572C7887347' @('lib/netstandard2.0/NAudio.Core.dll')
    Get-PackageFiles 'naudio.wasapi' '2.2.1' 'C8396B8DBAB86A2619EDFD9158BEAF18C21CB86677099B5594950FD8651B9D1A' @('lib/netstandard2.0/NAudio.Wasapi.dll')
    Get-PackageFiles 'microsoft.web.webview2' '1.0.3719.77' '2F6BE3A10A1A8D6D1FDE986AF4131DAB344F8181FFFE75590824E0F4B037ED73' @('lib/net462/Microsoft.Web.WebView2.Core.dll','lib/net462/Microsoft.Web.WebView2.Wpf.dll','runtimes/win-x64/native/WebView2Loader.dll','LICENSE.txt','NOTICE.txt')
)
$references = foreach ($name in @('PresentationFramework', 'PresentationCore', 'WindowsBase', 'System.Speech', 'UIAutomationClient', 'UIAutomationTypes')) {
    $assembly = Join-Path $framework "WPF\$name.dll"
    if (-not (Test-Path -LiteralPath $assembly)) { throw "找不到 $name.dll" }
    "/reference:$assembly"
}
$exe = Join-Path $out 'Heylily.exe'
$ui = Join-Path $PSScriptRoot 'Panel.xaml'
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | Select-Object -ExpandProperty FullName
$win = Join-Path $env:WINDIR 'System32\WinMetadata'
$icon = Join-Path $out 'Heylily.ico'
& (Join-Path $PSScriptRoot 'BuildIcon.ps1') -Destination $icon
& $compiler /nologo /target:winexe /platform:x64 /codepage:65001 "/out:$exe" "/win32icon:$icon" "/resource:$icon,Heylily.Icon.ico" "/resource:$ui,Heylily.Panel.xaml" "/reference:$framework\netstandard.dll" "/reference:$framework\System.Runtime.dll" "/reference:$framework\System.Runtime.WindowsRuntime.dll" "/reference:$win\Windows.Foundation.winmd" "/reference:$win\Windows.Media.winmd" "/reference:$win\Windows.Storage.winmd" /reference:System.Web.Extensions.dll /reference:System.Xaml.dll /reference:System.Net.Http.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Xml.Linq.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:System.Security.dll @references @packages @sources
if ($LASTEXITCODE -ne 0) { throw 'Heylily 编译失败。' }
Write-Output $exe
