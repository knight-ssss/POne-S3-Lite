param(
    [Parameter(Mandatory=$true)][string] $BuildDirectory,
    [Parameter(Mandatory=$true)][string] $Output,
    [string] $FirmwareImage,
    [string] $EsptoolPath,
    [switch] $Test
)

$ErrorActionPreference = 'Stop'
$build = [IO.Path]::GetFullPath($BuildDirectory)
$out = [IO.Path]::GetFullPath($Output)
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $out) | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$compiledDir = Join-Path $build 'compiled'
New-Item -ItemType Directory -Force -Path $compiledDir | Out-Null
$compiled = Join-Path $compiledDir ([IO.Path]::GetFileName($out))
if (!$FirmwareImage) {
    $firmwareDir = Join-Path $build 'firmware'
    & "$PSScriptRoot/Build-Firmware.ps1" -OutputDirectory $firmwareDir
    $FirmwareImage = Join-Path $firmwareDir 'AppleHidBridge.ino.merged.bin'
}
$FirmwareImage = (Get-Item -LiteralPath $FirmwareImage).FullName
if ((Get-Item -LiteralPath $FirmwareImage).Length -ne 8MB) { throw '需要 ESP32-S3 的 8 MB 合并镜像。' }
& python "$PSScriptRoot/Tests/verify_image.py" $FirmwareImage
if ($LASTEXITCODE) { throw '简化版固件校验失败。' }

# 使用 Espressif 的独立 Windows 发行包，客户端无需安装 Python 或 Arduino。
if (!$EsptoolPath) {
    $folder = Join-Path $build 'esptool-5.3.0'
    $EsptoolPath = Join-Path $folder 'esptool-windows-amd64/esptool.exe'
    if (!(Test-Path -LiteralPath $EsptoolPath)) {
        $archive = Join-Path $build 'esptool-v5.3.0-windows-amd64.zip'
        Invoke-WebRequest -Uri 'https://github.com/espressif/esptool/releases/download/v5.3.0/esptool-v5.3.0-windows-amd64.zip' -OutFile $archive
        if ((Get-FileHash -LiteralPath $archive).Hash -ne 'C86E30586E559F0AE5B41A828F21B4C69A7FC11A194E09391F5A2E31952B2471') {
            throw 'esptool 压缩包校验失败。'
        }
        Expand-Archive -LiteralPath $archive -DestinationPath $folder -Force
    }
}
$EsptoolPath = (Get-Item -LiteralPath $EsptoolPath).FullName
$notice = Join-Path (Split-Path -Parent $EsptoolPath) 'LICENSE'
if ((Get-FileHash -LiteralPath $EsptoolPath).Hash -ne 'C674F46A5D7DC2AD70A0D306A7A4B6B5F8B014B4089C6B46D33F75DEF48AE514' -or
    (Get-FileHash -LiteralPath $notice).Hash -ne '189B1AF95D661151E054CEA10C91B3D754E4DE4D3FECFB074C1FB29476F7167B') {
    throw '请使用 Espressif esptool v5.3.0 Windows x64 原版工具及其许可证。'
}
$gzip = Join-Path $compiledDir 'lite.bin.gz'
$hashes = Join-Path $compiledDir 'lite.sha256'
$data = [IO.File]::ReadAllBytes($FirmwareImage)
$stream = [IO.Compression.GZipStream]::new([IO.File]::Create($gzip), [IO.Compression.CompressionLevel]::Optimal)
try { $stream.Write($data, 0, $data.Length) } finally { $stream.Dispose() }
@((Get-FileHash -LiteralPath $FirmwareImage).Hash, (Get-FileHash -LiteralPath $EsptoolPath).Hash) |
    Set-Content -LiteralPath $hashes -Encoding ascii
$sources = (Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter '*.cs').FullName
$options = @(
    '/nologo', '/target:winexe', '/optimize+', '/codepage:65001', '/utf8output',
    "/out:$compiled", "/win32icon:$PSScriptRoot/POne.ico", "/win32manifest:$PSScriptRoot/POne.manifest",
    "/resource:$PSScriptRoot/POne.png,Mapper.POne.png", "/resource:$PSScriptRoot/eye.png,Mapper.Eye.png",
    "/resource:$PSScriptRoot/edit.png,Mapper.Edit.png", "/resource:$PSScriptRoot/delete.png,Mapper.Delete.png",
    "/resource:$gzip,Lite.Firmware.gz", "/resource:$hashes,Lite.Hashes",
    "/resource:$EsptoolPath,Lite.Esptool.exe", "/resource:$notice,Lite.Esptool.LICENSE",
    '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:Accessibility.dll',
    '/r:System.Management.dll', '/r:System.IO.Compression.dll', '/r:System.Security.dll'
)
if ($Test) { $options += '/define:PONE_TEST' }
& $csc @options @sources
if ($LASTEXITCODE) { throw "POne 编译失败（$LASTEXITCODE）。" }
& "$PSScriptRoot/Protect-POneExe.ps1" -InputFile $compiled -Output $out -BuildDirectory (Join-Path $build "obfuscation")
Get-FileHash -LiteralPath $out
