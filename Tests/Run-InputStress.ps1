param([switch] $Release, [switch] $Firmware)
$ErrorActionPreference = "Stop"
$exe = Join-Path ([IO.Path]::GetTempPath()) ("lite-input-" + [guid]::NewGuid() + ".exe")
$units = (Get-ChildItem (Split-Path $PSScriptRoot) -Filter "*.cs" -File).FullName
$flags = if (!$Release) { "/define:PONE_TEST" }
try {
    & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /nowarn:1690 /utf8output /codepage:65001 /target:exe /optimize+ /main:InputStress $flags /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Accessibility.dll /r:System.Management.dll /r:System.IO.Compression.dll /r:System.Security.dll "/out:$exe" @units "$PSScriptRoot\InputStress.cs"
    if ($LASTEXITCODE) { throw "Compilation failed" }
    if ($Firmware) { & $exe --firmware } else { & $exe }
    if ($LASTEXITCODE) { throw "Test failed" }
}
finally { if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe } }
