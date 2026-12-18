#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$path=Join-Path $PSScriptRoot 'DynamicNotch.msix'
$checksums=Join-Path $PSScriptRoot 'SHA256SUMS.txt'
$expected=(Get-Content -LiteralPath $checksums | Where-Object {$_ -match '  DynamicNotch\.msix$'}) -split '  '
if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $expected[0]) { throw 'MSIX checksum mismatch.' }
if (Get-Process -Name DynamicNotch -ErrorAction SilentlyContinue) {throw 'Quit Dynamic Notch in the tray before installing.'}
Add-AppxPackage -Path $path -AllowUnsigned
Write-Host 'Launch Dynamic Notch from Start.'
