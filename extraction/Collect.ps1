param([switch]$CheckOnly)
$ErrorActionPreference='Stop'
$exe=Join-Path $PSScriptRoot 'Reader.exe'
if((Get-FileHash -LiteralPath $exe).Hash -ne '65D4B68F1521AEC076378F853B53232B30E18660DB2594622BD4927A52DC3EEF'){throw 'Reader checksum failed'}
if($CheckOnly){
    & $exe
    if($LASTEXITCODE -ne 64){throw 'Reader startup failed'}
    Write-Host 'Offline launcher check passed.'
    exit 0
}
if(!([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Right-click START.cmd and choose Run as administrator.'}
$dir=New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot ('Results-'+(Get-Date -Format yyyyMMdd-HHmmss)))
Write-Host "Save this whole folder even if stopped. $($dir.FullName)"
Push-Location -LiteralPath $dir.FullName
try {
    Get-CimInstance Win32_ComputerSystem | Select-Object Manufacturer,Model,SystemSKUNumber | Format-List | Out-File system.txt
    Get-CimInstance Win32_OperatingSystem | Select-Object Caption,Version,BuildNumber | Format-List | Out-File system.txt -Append
    Get-CimInstance Win32_VideoController | Select-Object Name,PNPDeviceID,DriverVersion | Format-List | Out-File system.txt -Append
    Get-CimInstance -Namespace root\wmi -ClassName WmiMonitorID | Select-Object Active,InstanceName | Format-List | Out-File system.txt -Append
    $dll=Join-Path $env:windir 'System32\ControlLib.dll'
    $sha=(Get-FileHash -LiteralPath $dll).Hash
    $sig=Get-AuthenticodeSignature -LiteralPath $dll
    "$dll $((Get-Item -LiteralPath $dll).VersionInfo.FileVersion) $sha","$($sig.Status) $($sig.SignerCertificate.Subject)" | Out-File system.txt -Append
    Get-Content system.txt
    if($sig.Status -ne 'Valid'){throw 'Could not verify installed Intel library signature.'}
    $proc=Start-Process -FilePath $exe -WorkingDirectory $dir.FullName -ArgumentList $sha -NoNewWindow -Wait -PassThru
    $code=$proc.ExitCode
    if($code -ne 0){throw "Reader stopped ($code)."}
} catch {
    $_.Exception.Message | Out-File stopped.txt
    throw
} finally {
    @(Get-ChildItem -File -Recurse) | ForEach-Object {
        (Get-FileHash -LiteralPath $_.FullName).Hash+'  '+$_.FullName.Substring($dir.FullName.Length+1)
    } | Set-Content SHA256.txt -Encoding ascii
    Pop-Location
}



