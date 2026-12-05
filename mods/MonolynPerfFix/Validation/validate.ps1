param(
    [string]$GameRoot = 'A:\SteamLibrary\steamapps\common\RimWorld',
    [string]$WorkshopRoot = 'A:\SteamLibrary\steamapps\workshop\content\294100'
)
$ErrorActionPreference = 'Stop'
$mod = Split-Path -Parent $PSScriptRoot
$repoDll = Join-Path $mod '1.7\Assemblies\MonolynPerfFix.dll'
$driverCopy = Join-Path $PSScriptRoot 'Driver\bin\Release\net10.0\MonolynPerfFix.dll'
$driverDll = Join-Path $PSScriptRoot 'Driver\bin\Release\net10.0\Driver.dll'

dotnet build "$mod\Source\MonolynPerfFix.csproj" -c Release --nologo "-p:GameRoot=$GameRoot"
if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }

dotnet build "$PSScriptRoot\Driver\Driver.csproj" -c Release --nologo "-p:GameRoot=$GameRoot" "-p:WorkshopRoot=$WorkshopRoot"
if ($LASTEXITCODE -ne 0) { throw 'Driver build failed.' }

$repoHash = (Get-FileHash -LiteralPath $repoDll -Algorithm SHA256).Hash
$driverHash = (Get-FileHash -LiteralPath $driverCopy -Algorithm SHA256).Hash
if ($repoHash -ne $driverHash) { throw "Repo DLL and driver copy differ: $repoHash vs $driverHash" }

dotnet $driverDll
if ($LASTEXITCODE -ne 0) { throw "Validation failed with exit code $LASTEXITCODE." }

$inputs = @(
    "$GameRoot\Assembly-CSharp.dll",
    "$GameRoot\UnityStubs.dll",
    "$WorkshopRoot\2009463077\1.7\Assemblies\0Harmony.dll",
    "$WorkshopRoot\3742031864\1.7\Assemblies\ASEL.dll",
    $repoDll
)
Write-Output ''
Write-Output 'Validation inputs:'
$inputs | ForEach-Object { Get-FileHash -LiteralPath $_ -Algorithm SHA256 } |
    Select-Object Path, Hash | Format-Table -AutoSize | Out-String -Width 4096 | Write-Output
Write-Output "PASS: build + offline RED/GREEN. DLL SHA-256: $repoHash"
