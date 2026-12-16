param(
    [string] $ArduinoCli = 'arduino-cli',
    [string] $ToolsDirectory,
    [Parameter(Mandatory=$true)][string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$sketch = Join-Path $PSScriptRoot 'AppleHidBridge'
$fqbn = 'esp32:esp32:esp32s3:USBMode=default,CDCOnBoot=default,FlashMode=dio,FlashSize=8M'
$toolKey = 'esp-x32'
$toolFolder = 'xtensa-esp-elf'
$sdkFolder = 'esp32s3-libs'
$imageSize = 8MB
$output = [IO.Path]::GetFullPath($OutputDirectory)
$build = Join-Path $output 'obj'
$arguments = @(
    'compile', '--jobs', '6',
    '--fqbn', $fqbn,
    '--build-path', $build
)
$arguments += @('--output-dir', $output)
if ($ToolsDirectory) {
    $tools = (Resolve-Path -LiteralPath $ToolsDirectory).Path
    $arguments += @(
        '--build-property', ("runtime.tools.$toolKey.path=" + (Join-Path $tools $toolFolder))
        '--build-property', ("runtime.tools.$sdkFolder.path=" + (Join-Path $tools $sdkFolder))
        '--build-property', ('runtime.tools.esptool_py.path=' + (Join-Path $tools 'esptool-windows-amd64'))
    )
}

$resolved = @{}
& $ArduinoCli @arguments '--show-properties=expanded' $sketch | ForEach-Object {
    $key, $value = $_ -split '=', 2
    if ($value) { $resolved[$key] = $value }
}
if ($LASTEXITCODE -ne 0 -or !$resolved['compiler.sdk.path'] -or !$resolved['runtime.platform.path']) {
    throw "Could not resolve the Arduino toolchain for ESP32S3."
}

$sdk = $resolved['compiler.sdk.path']
$config = Get-Content -LiteralPath (Join-Path $sdk ($resolved['build.memory_type'] + '/include/sdkconfig.h')) -Raw
if ($config -match '(?m)^#define CONFIG_(SECURE_BOOT|SECURE_BOOT_V2_ENABLED|SECURE_FLASH_ENC_ENABLED|SECURE_ENABLE_SECURE_ROM_DL_MODE|SECURE_DISABLE_ROM_DL_MODE) 1\b') {
    throw 'Use a development SDK without irreversible security settings.'
}
$linkFlags = Join-Path $sdk 'flags/ld_flags'
$linkRecipe = $resolved['compiler.c.elf.flags']
$responseFile = '@' + $sdk + '/flags/ld_flags'
if (!$linkRecipe -or !$linkRecipe.Contains($responseFile)) { throw 'Unexpected Arduino linker configuration.' }
New-Item -ItemType Directory -Path $output -Force | Out-Null
# 更改构建选项时，Arduino CLI 可能清除目标文件目录。
$releaseFlags = Join-Path $output 'release-ld-flags'
(Get-Content -LiteralPath $linkFlags -Raw) -replace '(?<!\S)-fno-lto(?!\S)', '' |
    Set-Content -LiteralPath $releaseFlags -Encoding ascii

$sourcePrefix = $PSScriptRoot.Replace('\', '/')
$platformPrefix = $resolved['runtime.platform.path'].Replace('\', '/')
$pathMaps = ('"-ffile-prefix-map={0}=/src" "-ffile-prefix-map={1}=/arduino"' -f $sourcePrefix, $platformPrefix)
$properties = @(
    'compiler.optimization_flags=-Os -g0 -fno-ident'
    "compiler.c.extra_flags=$pathMaps"
    "compiler.cpp.extra_flags=-flto -ffat-lto-objects $pathMaps"
    ('compiler.c.elf.flags=' + $linkRecipe.Replace($responseFile, '@' + $releaseFlags).Replace('\', '/'))
    'compiler.c.elf.extra_flags=-Os -flto=4 -fuse-linker-plugin -Wl,--strip-debug'
)
foreach ($property in $properties) {
    $arguments += @('--build-property', $property)
}

& $ArduinoCli @arguments $sketch
if ($LASTEXITCODE -ne 0) { throw "Arduino build failed (exit code $LASTEXITCODE)." }

$image = Join-Path $output 'AppleHidBridge.ino.merged.bin'
if ((Get-Item -LiteralPath $image).Length -ne $imageSize) { throw 'Unexpected merged image size.' }
Get-FileHash -LiteralPath $image -Algorithm SHA256
