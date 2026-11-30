param(
    [Parameter(Mandatory = $true)][string]$QaDirectory,
    [string]$GameRoot = 'A:\SteamLibrary\steamapps\common\RimWorld',
    [string]$WorkshopRoot = 'A:\SteamLibrary\steamapps\workshop\content\294100'
)
$ErrorActionPreference = 'Stop'
$mod = Split-Path -Parent $PSScriptRoot
$driver = Join-Path $PSScriptRoot 'bin/Release/net10.0/Validation.dll'
$env:RIMWORLD_ROOT = $GameRoot
$env:RIMWORLD_WORKSHOP_ROOT = $WorkshopRoot

dotnet build "$mod\Source\RimIOTCompatFix.csproj" -c Release --nologo "-p:GameRoot=$GameRoot" "-p:WorkshopRoot=$WorkshopRoot"
if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
dotnet build "$PSScriptRoot\Validation.csproj" -c Release --nologo "-p:GameRoot=$GameRoot" "-p:WorkshopRoot=$WorkshopRoot"
if ($LASTEXITCODE -ne 0) { throw 'Validation build failed.' }
foreach ($mode in @('bind', 'red', 'green')) {
    dotnet $driver $mode $QaDirectory
    if ($LASTEXITCODE -ne 0) { throw "Validation mode failed: $mode" }
}
$inputs = @(
    "$GameRoot\Assembly-CSharp.dll",
    "$GameRoot\UnityStubs.dll",
    "$WorkshopRoot\2009463077\1.7\Assemblies\0Harmony.dll",
    "$WorkshopRoot\3723972815\1.6\Assemblies\RimIOT.dll",
    "$WorkshopRoot\3723972815\1.6\ASF\Assemblies\RimIOT.Compat.ASF.dll",
    "$WorkshopRoot\3033901359\1.6\Assemblies\AdaptiveStorageFramework.dll",
    "$mod\Assemblies\RimIOTCompatFix.dll"
)
$receiptDirectory = Join-Path $QaDirectory 'receipts'
New-Item -ItemType Directory -Force $receiptDirectory | Out-Null
$inputs | ForEach-Object { Get-FileHash -LiteralPath $_ -Algorithm SHA256 } |
    Select-Object Path,Hash | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $receiptDirectory 'validation-inputs.sha256.json') -Encoding utf8
Write-Output "PASS: bind + RED + GREEN isolated phases. SHA256 receipts: $receiptDirectory"
