param([switch]$Test)
$ErrorActionPreference='Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or $PSVersionTable.PSVersion -lt [version]'5.1') {
 throw 'Use Windows PowerShell 5.1 (powershell.exe), not pwsh.'
}
$f=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path -LiteralPath "$f\csc.exe")) { throw 'Install the x64 .NET Framework 4.x compiler.' }
Push-Location -LiteralPath $PSScriptRoot
try {
 $exe=(Resolve-Path restore/PanelRestore.exe).Path
 if((Get-FileHash -LiteralPath $exe).Hash -ne '5D7DC6762DB6F2FAA5606EEDF8B747C8589D34F17DD5B10046BB8E852497F6B8'){throw 'Unexpected release binary'}
 $assembly=[Reflection.Assembly]::ReflectionOnlyLoadFrom($exe)
 New-Item -ItemType Directory build -Force | Out-Null
 $res=foreach($name in 'baseline','mcu','legacy','worker','candidate','vector'){
   $stream=$assembly.GetManifestResourceStream($name)
   $reader=New-Object IO.BinaryReader($stream)
   $bytes=$reader.ReadBytes($stream.Length)
   $reader.Close()
   $path=Join-Path $PSScriptRoot "build/$name"
   [IO.File]::WriteAllBytes($path,$bytes)
   if($name -in 'candidate','vector'){
     $file=if($name -eq 'candidate'){'donor/CL09_0102.bin'}else{'donor/CL09_0102.vec'}
     if((Get-FileHash -LiteralPath $path).Hash -ne (Get-FileHash -LiteralPath $file).Hash){throw "Donor mismatch $name"}
   }
   "/resource:build\$name,$name"
 }
 & "$f\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /warnaserror+ /main:Book3Restore /out:build\Review.exe "/reference:$f\System.IO.Compression.dll" "/reference:$f\System.IO.Compression.FileSystem.dll" "/reference:$f\System.Management.dll" @res src\*.cs
 if($LASTEXITCODE){throw 'Compile failed'}
 if ($Test) {
   $sample=@(
     'ctlInit reported supported version 0x00010000'
     'ctlEnumerateDevices count 1'
     'ctlEnumerateDisplayOutputs count 1'
     'ctlGetDisplayProperties adapter 0 output 0 -> 0x00000000, encoder 0x00800050'
     'ctlClose -> 0x00000000'
   )
   $sample | Set-Content -LiteralPath build\valid.txt -Encoding ASCII
   $sample.Replace('Devices count 1','Devices count 2') | Set-Content -LiteralPath build\invalid.txt -Encoding ASCII
   & .\build\Review.exe test build\valid.txt build\invalid.txt
   if ($LASTEXITCODE) { throw 'Offline tests failed' }
 }
}finally{Pop-Location}

