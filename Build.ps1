[CmdletBinding()]
param([switch]$Test, [switch]$MediaTest, [switch]$SkipMsix)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_NOLOGO='1'
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
Set-Location -LiteralPath $PSScriptRoot

function Expand-VerifiedTool([string]$Url,[string]$Hash,[string]$Algorithm,[string]$Target) {
    $location=Join-Path $PSScriptRoot $Target
    $archive=Join-Path $PSScriptRoot ('.tools\'+[Guid]::NewGuid().ToString('N')+'.zip')
    New-Item -ItemType Directory -Force -Path $location | Out-Null
    try {
        Write-Host "Downloading $Url"
        Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $archive
        if ((Get-FileHash -LiteralPath $archive -Algorithm $Algorithm).Hash -ne $Hash) {throw 'Tool integrity check failed.'}
        & tar.exe -xf $archive -C $location
        if ($LASTEXITCODE) {throw 'Could not extract tool.'}
    } finally { if (Test-Path -LiteralPath $archive) {Remove-Item -LiteralPath $archive} }
}
function Invoke-DotnetStep {
    & dotnet @args
    if ($LASTEXITCODE) {throw "dotnet failed: $args"}
}

$localSdk=Join-Path $PSScriptRoot '.tools\sdk'
$hasSdk=(Get-Command dotnet -ErrorAction SilentlyContinue) -and ((dotnet --list-sdks) -match '^10\.')
if ((Test-Path "$localSdk\dotnet.exe") -or !$hasSdk) {
    if (!(Test-Path "$localSdk\dotnet.exe")) {
        Expand-VerifiedTool 'https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip' '0F6F74B00A3A610520F722AE54EF00FDD5039DF797EAE23F42ED705A0D7D156759CA4AEDBF888F5039D60D75E9A547E330E03E3F73A567A06C519FB09237C282' 'SHA512' '.tools\sdk'
    }
    $env:DOTNET_ROOT=$localSdk
    $env:PATH="$localSdk;$env:PATH"
}
Invoke-DotnetStep build DynamicNotch.slnx -c Release
if ($MediaTest) { Invoke-DotnetStep run --project tests -c Release --no-build -- --media }
elseif ($Test) {
    Invoke-DotnetStep run --project tests -c Release --no-build -- --favorites
    Invoke-DotnetStep run --project tests -c Release --no-build -- --background
    Invoke-DotnetStep run --project tests -c Release --no-build -- --happ
    Invoke-DotnetStep run --project tests -c Release --no-build -- --incy
    Invoke-DotnetStep run --project tests -c Release --no-build -- --clips-only
    $profileId = [guid]::NewGuid().ToString('N')
    Invoke-DotnetStep run --project tests -c Release --no-build -- --write-profile $profileId
    Invoke-DotnetStep run --project tests -c Release --no-build -- --read-profile $profileId
}

$dist=Join-Path $PSScriptRoot 'out'
$portable=Join-Path $dist 'Portable'
# Keep MSBuild property switches intact when passing through a PowerShell function.
Invoke-DotnetStep publish src -c Release -r win-x64 --self-contained true -o $portable '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:DebugType=None' '-p:EnableCompressionInSingleFile=false'
$exe=Join-Path $portable 'DynamicNotch.exe'
if (!(Test-Path -LiteralPath $exe)) {throw 'No executable'}
$built=@($exe)
if (!$SkipMsix) {
    $makeappx=Join-Path $PSScriptRoot '.tools\kit\bin\10.0.26100.0\x64\makeappx.exe'
    if (!(Test-Path $makeappx)) {
        Expand-VerifiedTool 'https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools/10.0.26100.9457/microsoft.windows.sdk.buildtools.10.0.26100.9457.nupkg' '4C2E0D85F3490E7F7C065C35B4C47FE913B1BC9627E9711AE349B2CDC7EDC791' 'SHA256' '.tools\kit'
    }
    $msix=Join-Path $dist 'DynamicNotch.msix'
    $mapping=Join-Path $dist 'package-map.txt'
    $map=@('[Files]')
    foreach ($pair in @(@($exe,'DynamicNotch.exe'),@('package\AppxManifest.xml','AppxManifest.xml'),@('src\Assets\Logo.png','Logo.png'))) {
        $map+='"'+(Resolve-Path -LiteralPath $pair[0]).Path+'" "' + $pair[1]+'"'
    }
    foreach ($notice in (Get-ChildItem -LiteralPath 'licenses' -File)) {
        $map+='"'+$notice.FullName+'" "licenses\'+$notice.Name+'"'
    }
    [IO.File]::WriteAllLines($mapping,$map,[Text.Encoding]::Unicode)
    & $makeappx pack /o /f $mapping /p $msix
    if ($LASTEXITCODE) {throw 'MakeAppx failed.'}
    Copy-Item -LiteralPath 'package\Install-MSIX.ps1' -Destination $dist -Force
    $built+=$msix
}
$built | ForEach-Object {Get-FileHash -LiteralPath $_ -Algorithm SHA256} | ForEach-Object {$_.Hash+'  '+(Split-Path $_.Path -Leaf)} | Set-Content -Encoding ascii -Path "$dist\SHA256SUMS.txt"
Write-Host "Done: $dist"
