$ErrorActionPreference='Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $f=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
    New-Item -ItemType Directory build -Force | Out-Null
    $sources=Get-ChildItem -LiteralPath src -Filter *.cs -File |
        Where-Object { $_.Name -notin 'AssemblyInfo.cs','Book3Restore.cs' } |
        Select-Object -ExpandProperty FullName
    & "$f\csc.exe" /nologo /platform:x64 /optimize+ /warnaserror+ /main:UsbReader /out:build\ReaderReview.exe "/reference:$f\System.IO.Compression.dll" "/reference:$f\System.IO.Compression.FileSystem.dll" "/reference:$f\System.Management.dll" @sources extraction\UsbReader.cs
    if ($LASTEXITCODE) { throw 'Reader compile failed' }
    & .\build\ReaderReview.exe
    if ($LASTEXITCODE -ne 64) { throw 'Reader startup failed' }
    Write-Host 'Reader review build and offline startup passed.'
} finally { Pop-Location }
