param(
    [Parameter(Mandatory=$true)][string] $InputFile,
    [Parameter(Mandatory=$true)][string] $Output,
    [Parameter(Mandatory=$true)][string] $BuildDirectory
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$source = (Get-Item -LiteralPath $InputFile).FullName
$outputPath = [IO.Path]::GetFullPath($Output)
$build = [IO.Path]::GetFullPath($BuildDirectory)
$run = Join-Path $build ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run -Force | Out-Null

$version = '2.2.50'
$expectedHash = '8790E1E36D613613311EC512129A6701C63576428692F20A95988A351FDC3187'
$cache = Join-Path $env:LOCALAPPDATA 'POneBuildTools'
$package = Join-Path $cache "obfuscar.$version.nupkg"
if (!(Test-Path -LiteralPath $package -PathType Leaf)) {
    $download = Join-Path $run "obfuscar.$version.nupkg"
    Invoke-WebRequest -UseBasicParsing -TimeoutSec 45 -OutFile $download -Uri (
        "https://api.nuget.org/v3-flatcontainer/obfuscar/$version/obfuscar.$version.nupkg")
    if ((Get-FileHash -LiteralPath $download).Hash -ne $expectedHash) { throw 'Obfuscar 下载校验失败。' }
    New-Item -ItemType Directory -Path $cache -Force | Out-Null
    try { [IO.File]::Move($download, $package) }
    catch [IO.IOException] { if (!(Test-Path -LiteralPath $package -PathType Leaf)) { throw } }
}
if ((Get-FileHash -LiteralPath $package).Hash -ne $expectedHash) { throw 'Obfuscar 工具包校验失败。' }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$tools = Join-Path $run 'tool'
[IO.Compression.ZipFile]::ExtractToDirectory($package, $tools)
$target = Join-Path $run 'protected'
$config = Join-Path $run 'obfuscar.xml'
$xml = @"
<Obfuscator>
  <Var name="InPath" value="$([Security.SecurityElement]::Escape((Split-Path -Parent $source)))" />
  <Var name="OutPath" value="$([Security.SecurityElement]::Escape($target))" />
  <Var name="KeepPublicApi" value="true" />
  <Var name="HidePrivateApi" value="true" />
  <Var name="RenameProperties" value="false" />
  <Var name="RenameEvents" value="false" />
  <Var name="HideStrings" value="false" />
  <Var name="UseUnicodeNames" value="false" />
  <Var name="XmlMapping" value="true" />
  <Module file="$([Security.SecurityElement]::Escape($source))" />
</Obfuscator>
"@
[IO.File]::WriteAllText($config, $xml, [Text.UTF8Encoding]::new($false))
& (Join-Path $tools 'tools/Obfuscar.Console.exe') $config
$protected = Join-Path $target ([IO.Path]::GetFileName($source))
if ($LASTEXITCODE -or !(Test-Path -LiteralPath $protected -PathType Leaf) -or
    !(Test-Path -LiteralPath (Join-Path $target 'Mapping.xml') -PathType Leaf)) {
    throw 'POne EXE 混淆失败。'
}
$originalVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($source)
$protectedVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($protected)
if ($protectedVersion.FileVersion -ne $originalVersion.FileVersion -or
    $protectedVersion.ProductName -ne $originalVersion.ProductName) {
    throw '混淆后的 EXE 版本或产品名不符。'
}
New-Item -ItemType Directory -Path (Split-Path -Parent $outputPath) -Force | Out-Null
[IO.File]::Copy($protected, $outputPath, $true)
