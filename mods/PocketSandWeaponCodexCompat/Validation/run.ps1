param(
    [string]$GameRoot = 'A:/SteamLibrary/steamapps/common/RimWorld',
    [string]$WorkshopRoot = 'A:/SteamLibrary/steamapps/workshop/content/294100',
    [string]$HarmonyPath = '',
    [string]$CecilPath = "$HOME/.nuget/packages/mono.cecil/0.11.6/lib/netstandard2.0/Mono.Cecil.dll"
)
$ErrorActionPreference = 'Stop'
$work = Join-Path $env:TEMP 'opencode/pocketsand-codex/validation'
New-Item -ItemType Directory -Force $work | Out-Null
if (!$HarmonyPath) { $HarmonyPath = Join-Path $WorkshopRoot '2009463077/1.7/Assemblies/0Harmony.dll' }
$mod = Split-Path -Parent $PSScriptRoot
$patch = Join-Path $mod '1.7/Assemblies/PocketSandWeaponCodexCompat.dll'
$reservations = Join-Path (Split-Path -Parent $mod) 'PocketSandEquipReservationFix/1.7/Assemblies/PocketSandEquipReservationFix.dll'
$pocket = Join-Path $WorkshopRoot '2226330302/1.6/Assemblies/PocketSand.dll'
$asel = Join-Path $WorkshopRoot '3742031864/1.7/Assemblies/ASEL.dll'
foreach ($file in @($patch,$reservations,$pocket,$asel,$HarmonyPath,$CecilPath)) { if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing offline dependency: $file" } }
& dotnet build (Join-Path $PSScriptRoot 'Validation.csproj') -c Release --nologo "-p:GameRoot=$GameRoot" "-p:HarmonyPath=$HarmonyPath"
if ($LASTEXITCODE) { throw 'Validation build failed.' }

Add-Type -Path $CecilPath
$resolver = [Mono.Cecil.DefaultAssemblyResolver]::new()
$resolver.AddSearchDirectory($GameRoot)
$reader = [Mono.Cecil.ReaderParameters]::new()
$reader.AssemblyResolver = $resolver
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $GameRoot 'Assembly-CSharp.dll'), $reader)
# Keep Scribe, ThingOwners, job and reservation logic. Isolate filesystem and
# config bootstrap, Unity logging, and renderer-only reservation initializers.
$boundaries = @{
    'Verse.ModsConfig' = @('.cctor')
    'Verse.ModLister' = @('.cctor')
    'Verse.Log' = @('.cctor','Message','Warning','Error','ErrorOnce','WarningOnce')
    'Verse.AI.ReservationManager' = @('.cctor')
    'Verse.PawnDestinationReservationManager' = @('.cctor')
}
foreach ($type in $boundaries.Keys) {
    foreach ($method in $assembly.MainModule.GetType($type).Methods) {
        if ($method.Name -in $boundaries[$type] -and $method.HasBody -and $method.ReturnType.FullName -eq 'System.Void') {
            $method.Body = [Mono.Cecil.Cil.MethodBody]::new($method)
            $method.Body.GetILProcessor().Append([Mono.Cecil.Cil.Instruction]::Create([Mono.Cecil.Cil.OpCodes]::Ret))
        }
    }
}
$assembly.Write((Join-Path $work 'Assembly-CSharp.dll'))
$assembly.Dispose(); $resolver.Dispose()

$args = @($work,$GameRoot,$HarmonyPath,$pocket,$asel,$reservations,$patch) | ForEach-Object { [IO.Path]::GetFullPath($_) }
& dotnet (Join-Path $PSScriptRoot 'bin/Release/net10.0/Validation.dll') @args
if ($LASTEXITCODE) { throw "Real-DLL validation failed ($LASTEXITCODE)." }
$driftDir = Join-Path $work 'signature-drift'
New-Item -ItemType Directory -Force $driftDir | Out-Null
$driftPath = Join-Path $driftDir 'ASEL.dll'
$resolver = [Mono.Cecil.DefaultAssemblyResolver]::new()
$resolver.AddSearchDirectory($GameRoot)
$reader.AssemblyResolver = $resolver
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($asel, $reader)
($assembly.MainModule.GetType('ASEL.CompWeaponCodexStorage').Fields | Where-Object Name -eq 'weapons').Name = 'renamedForContractDriftTest'
$assembly.Write($driftPath)
$assembly.Dispose(); $resolver.Dispose()
$args[4] = $driftPath
& dotnet (Join-Path $PSScriptRoot 'bin/Release/net10.0/Validation.dll') @args --drift
if ($LASTEXITCODE) { throw "Contract drift validation failed ($LASTEXITCODE)." }
