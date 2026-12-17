param(
    [Parameter(Mandatory = $true)][string]$Qa
)
$ErrorActionPreference = 'Stop'
$Qa = [IO.Path]::GetFullPath($Qa)
New-Item -ItemType Directory -Path $Qa -Force | Out-Null

$sourceDll = Join-Path $PSScriptRoot '../Source/bin/Release/net10.0/UFLIMasterworkLetterToggle.dll'
$shippedDll = Join-Path $PSScriptRoot '../1.7/Assemblies/UFLIMasterworkLetterToggle.dll'

& dotnet build (Join-Path $PSScriptRoot 'Validation.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw 'Validation build failed.' }

if (-not (Test-Path $shippedDll)) { throw "Shipped DLL missing: $shippedDll" }
$sourceHash = (Get-FileHash -Algorithm SHA256 $sourceDll).Hash
$shippedHash = (Get-FileHash -Algorithm SHA256 $shippedDll).Hash
if ($sourceHash -ne $shippedHash) { throw "Shipped DLL does not match the build: $shippedHash != $sourceHash" }
Write-Host "PASS: shipped DLL matches Source build ($shippedHash)."

$driver = Join-Path $PSScriptRoot 'bin/Release/net10.0/Validation.dll'
$runs = @(
    @('bind'),
    @('red'),
    @('green'),
    @('drift', 'missing-ufli'),
    @('drift', 'bad-produce'),
    @('drift', 'missing-gizmos')
)

foreach ($run in $runs) {
    $name = ($run -join '-')
    & dotnet $driver @run $Qa 2>&1 | Tee-Object -FilePath (Join-Path $Qa "validation-$name.log")
    if ($LASTEXITCODE -ne 0) { throw "$name validation failed." }
}
