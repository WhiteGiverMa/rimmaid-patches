param(
    [string]$Qa = "C:\Users\A1337\AppData\Local\Temp\opencode\ufli-dropproduct-20261216"
)

$ErrorActionPreference = "Stop"
$project = $PSScriptRoot
$mod = Split-Path $project -Parent
$qaFull = [System.IO.Path]::GetFullPath($Qa)
New-Item -ItemType Directory -Path $qaFull -Force | Out-Null

Write-Host "QA: $qaFull"

& dotnet build (Join-Path $mod "Source/UFLIDropProductAtFeet.csproj") -c Release
if ($LASTEXITCODE -ne 0) { throw "Source build failed with exit code $LASTEXITCODE" }

& dotnet build (Join-Path $project "Validation.csproj") -c Release
if ($LASTEXITCODE -ne 0) { throw "Validation build failed with exit code $LASTEXITCODE" }

$sourceDll = Join-Path $mod "Source/bin/Release/net10.0/UFLIDropProductAtFeet.dll"
$shippedDll = Join-Path $mod "1.7/Assemblies/UFLIDropProductAtFeet.dll"
if (-not (Test-Path $shippedDll)) { throw "Shipped DLL missing: $shippedDll" }
$sourceHash = (Get-FileHash -Algorithm SHA256 $sourceDll).Hash
$shippedHash = (Get-FileHash -Algorithm SHA256 $shippedDll).Hash
if ($sourceHash -ne $shippedHash) { throw "Shipped DLL does not match the build: $shippedHash != $sourceHash" }
Write-Host "PASS: shipped DLL matches Source build ($shippedHash)."

$driver = Join-Path $project "bin/Release/net10.0/Validation.dll"
$runs = @(
    @('bind'),
    @('red'),
    @('green'),
    @('drift', 'missing-ufli'),
    @('drift', 'bad-deliver'),
    @('drift', 'bad-near'),
    @('drift', 'missing-gizmos')
)

foreach ($run in $runs) {
    $name = ($run -join '-')
    & dotnet $driver @run $qaFull 2>&1 | Tee-Object -FilePath (Join-Path $qaFull "validation-$name.log")
    if ($LASTEXITCODE -ne 0) {
        throw "Validation '$name' failed with exit code $LASTEXITCODE"
    }
}

Write-Host "Validation complete. Logs are in $qaFull"
