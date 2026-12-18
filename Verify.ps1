param(
    [string]$GameDirectory = $env:GameDirectory,
    [ValidateSet('Release','Debug')][string]$Configuration = 'Release',
    [switch]$ResourcesOnly,
    [switch]$ContractsOnly
)
$ErrorActionPreference = 'Stop'

function Assert-FileHash($Path, $Expected) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Expected) { throw "Changed file: $Path" }
}

function Get-StringSet($Values) {
    $set = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($value in $Values) {
        if ([string]::IsNullOrWhiteSpace($value) -or !$set.Add($value)) { throw "Empty or duplicate name: $value" }
    }
    return ,$set
}

# Pin the r1 manifest to its published bytes. Its hashes cover all input files, metadata and individual patterns.
$release = Join-Path $PSScriptRoot 'Effects'
$inputs = Join-Path $PSScriptRoot 'EffectInputs'
$manifestFile = Join-Path $release 'manifest.json'
Assert-FileHash $manifestFile '63F0CE3E108EC429EB3B5964659222190F8CADE11A1C0FB5D3DAD889A300236B'
$manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath $manifestFile | ConvertFrom-Json
$legacyNames = Get-StringSet $manifest.effects.name
if ($legacyNames.Count -ne 28) { throw 'Unexpected r1 manifest' }
# Source archives only include the name manifest. A partial resource tree must still fail verification.
$patterns = Join-Path $release 'Effects'
$metadata = Join-Path $release 'effect-metadata.csv'
if ($ResourcesOnly -or (Test-Path -LiteralPath $inputs) -or (Test-Path -LiteralPath $patterns) -or (Test-Path -LiteralPath $metadata)) {
    Assert-FileHash (Join-Path $inputs 'event-contract.json') $manifest.input_sha256.catalog
    Assert-FileHash (Join-Path $inputs 'effect-profiles.json') $manifest.input_sha256.profiles
    Assert-FileHash (Join-Path $inputs 'layout.json') $manifest.input_sha256.layout
    Assert-FileHash $metadata $manifest.metadata_sha256
    $files = Get-ChildItem -File -LiteralPath $patterns -Filter '*.asset_json'
    if (!$legacyNames.SetEquals([string[]]$files.BaseName)) { throw 'Unexpected r1 resource set' }
    foreach ($effect in $manifest.effects) { Assert-FileHash (Join-Path $release $effect.file) $effect.sha256 }
    Write-Output "PASS r1: $($legacyNames.Count) original resources, unchanged inputs and CSV"
    if ($ResourcesOnly) { return }
} else {
    Write-Output 'SKIP r1 effect files: source-only checkout. Verified the original name manifest.'
}

# The current SDK contract is independent of the frozen r1 effect distribution.
$contracts = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'ModEvents.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$history = @($contracts.migrationHistory)
if ($history.Count -ne 12) { throw 'Expected migrations through 1.4.20' }
$previous = $history[0]
$migration = $history[1]
$releaseChange = $history[2]
$heartbeatChange = $history[3]
$actionChange = $history[4]
$zipChange = $history[5]
$gunChange = $history[6]
$poseChange = $history[7]
$focusChange = $history[8]
$drawChange = $history[9]
$gloveChange = $history[10]
$damageChange = $history[11]
$hipChange = $contracts.migration
$hipIds = Get-StringSet @('LeftHipSLot','RightHipSLot')
$damageRetired = Get-StringSet $damageChange.retiredEventNames
$gloveIds = Get-StringSet @('LeftGloveSlotInput','LeftGloveSlotOutput','RightGloveSlotInput','RightGloveSlotOutput')
$drawRetired = Get-StringSet $drawChange.retiredEventNames
$poseRetired = Get-StringSet $poseChange.retiredEventNames
$gunRetired = Get-StringSet $gunChange.retiredEventNames
if ($contracts.schemaVersion -ne 2 -or $contracts.legacyEffectCount -ne $legacyNames.Count -or
    $contracts.modVersion -cne '1.4.22' -or $contracts.activeEventCount -ne 144 -or
    $previous.fromVersion -cne '1.2.1' -or $previous.toVersion -cne '1.3.0' -or
    $previous.fromActiveCount -ne 114 -or $previous.toActiveCount -ne 119 -or
    $migration.fromVersion -cne $previous.toVersion -or $migration.toVersion -cne '1.3.1' -or
    $migration.fromActiveCount -ne $previous.toActiveCount -or $migration.toActiveCount -ne 121 -or
    $releaseChange.fromVersion -cne $migration.toVersion -or $releaseChange.toVersion -cne '1.4.0' -or
    $releaseChange.fromActiveCount -ne $migration.toActiveCount -or $releaseChange.toActiveCount -ne 137 -or
    $heartbeatChange.fromVersion -cne '1.4.1' -or $heartbeatChange.toVersion -cne '1.4.2' -or
    $heartbeatChange.fromActiveCount -ne $releaseChange.toActiveCount -or $heartbeatChange.toActiveCount -ne 138 -or
    $actionChange.fromVersion -cne '1.4.8' -or $actionChange.toVersion -cne '1.4.9' -or
    $actionChange.fromActiveCount -ne $heartbeatChange.toActiveCount -or $actionChange.toActiveCount -ne 147 -or
    $zipChange.fromVersion -cne $actionChange.toVersion -or $zipChange.toVersion -cne '1.4.10' -or
    $zipChange.fromActiveCount -ne $actionChange.toActiveCount -or $zipChange.toActiveCount -ne $gunChange.fromActiveCount -or
    $gunChange.fromVersion -cne '1.4.11' -or $gunChange.toVersion -cne '1.4.12' -or
    $gunChange.toActiveCount -ne $poseChange.fromActiveCount -or $gunChange.addedEventNames.Count -ne 0 -or
    !$gunRetired.SetEquals([string[]]@('LeftHandWeaponDryFire','RightHandWeaponDryFire')) -or
    $poseChange.fromVersion -cne $gunChange.toVersion -or $poseChange.toVersion -cne '1.4.13' -or
    $poseChange.toActiveCount -ne $focusChange.fromActiveCount -or $poseChange.addedEventNames.Count -ne 0 -or
    !$poseRetired.SetEquals([string[]]@('LeftHandAttackCharge','RightHandAttackCharge')) -or
    $focusChange.fromVersion -cne '1.4.15' -or $focusChange.toVersion -cne '1.4.16' -or
    $focusChange.fromActiveCount -ne 144 -or $focusChange.toActiveCount -ne 145 -or
    $drawChange.fromVersion -cne $focusChange.toVersion -or $drawChange.toVersion -cne '1.4.17' -or
    $drawChange.fromActiveCount -ne $focusChange.toActiveCount -or $drawChange.toActiveCount -ne $gloveChange.fromActiveCount -or
    !$drawRetired.SetEquals([string[]]@('LeftHandBowDraw','RightHandBowDraw')) -or ($drawChange.addedEventNames -join ',') -cne 'BowDraw' -or
    $gloveChange.fromVersion -cne '1.4.18' -or $gloveChange.toVersion -cne '1.4.19' -or
    $gloveChange.toActiveCount -ne 147 -or ($gloveChange.retiredEventNames -join ',') -cne 'GloveSlot' -or
    $damageChange.fromVersion -cne $gloveChange.toVersion -or $damageChange.toVersion -cne '1.4.20' -or
    $damageChange.fromActiveCount -ne $gloveChange.toActiveCount -or $damageChange.toActiveCount -ne 143 -or
    $damageChange.addedEventNames.Count -ne 0 -or
    !$damageRetired.SetEquals([string[]]@('PlayerDamageFront','PlayerDamageLeft','PlayerDamageBack','PlayerDamageRight')) -or
    $hipChange.fromVersion -cne $damageChange.toVersion -or $hipChange.toVersion -cne '1.4.21' -or
    $hipChange.fromActiveCount -ne $damageChange.toActiveCount -or $hipChange.toActiveCount -ne $contracts.activeEventCount -or
    ($hipChange.retiredEventNames -join ',') -cne 'LegSlot' -or !$hipIds.SetEquals([string[]]$hipChange.addedEventNames) -or
    !$gloveIds.SetEquals([string[]]$gloveChange.addedEventNames) -or
    $focusChange.retiredEventNames.Count -ne 0 -or ($focusChange.addedEventNames -join ',') -cne 'PlayerFocusStart' -or
    $actionChange.retiredEventNames.Count -ne 0 -or
    $heartbeatChange.retiredEventNames.Count -ne 0 -or ($heartbeatChange.addedEventNames -join ',') -cne 'PlayerHeartbeat') {
    throw 'Invalid event schema, migration history or counts'
}
$direction = $contracts.damageDirection
$zip = $contracts.zipLine
$zipIds = Get-StringSet $zip.eventNames
$zipAdded = Get-StringSet $zipChange.addedEventNames
$zipRetired = Get-StringSet $zipChange.retiredEventNames
if (!$zipIds.SetEquals([string[]]@('LeftHandZipLine','RightHandZipLine')) -or !$zipAdded.SetEquals($zipIds) -or
    !$zipRetired.SetEquals([string[]]@('PlayerZipLine')) -or $zip.PSObject.Properties['event'] -or
    $zip.selectBy -cne 'supportingLocalHand' -or $zip.cadence -cne 'perHand' -or
    $zipChange.routing.zipLine.eventSet -cne 'zipLine.eventNames' -or $zipChange.routing.zipLine.selectBy -cne $zip.selectBy -or
    $zip.intervalMilliseconds -ne 80 -or $zip.firstPulse -cne 'onConfirmedHandSupport' -or
    $zip.repeatWhile -cne 'handSupportsLocalRiderMovingAlongRope' -or $zip.clock -cne 'unscaled' -or
    $zip.missedPulses -cne 'skip') { throw 'Invalid zip line event contract' }
if ($direction.logField -cne 'angle' -or $direction.range -cne '[0,360)' -or
    $direction.reference -cne 'cameraHorizontalForwardAtImpact' -or $direction.positive -cne 'counterclockwiseFromAbove' -or
    $direction.source -cne 'responsibleMonsterPosition' -or $direction.physicalProjectileSource -cne 'responsibleNpcForThisFlight' -or
    $direction.origin -cne 'localPlayerBodyPosition' -or
    $direction.unit -cne 'degrees' -or $direction.unknown -cne 'unknown' -or $direction.trackingFallback -cne 'activeLocalHeadset' -or
    (@($direction.front, $direction.left, $direction.back, $direction.right) -join ',') -cne '0,90,180,270' -or
    $direction.event -cne 'PlayerDamage' -or $direction.horizontalSectors -ne 8 -or $direction.verticalInput -ne 0 -or
    $direction.knownAnglePlayback -cne 'rotateCopyOfFrontTemplate' -or $direction.unknownAnglePlayback -cne 'playUnmodifiedNamedTemplate') {
    throw 'Invalid camera-relative damage direction contract'
}
$newSuffixes = Get-StringSet $contracts.handEventSuffixes
$impact = $contracts.ordinaryHandImpact
$ordinaryHits = Get-StringSet @('MeleeHit','PunchHit','WeaponSurfaceHit','WeaponPropHit','PunchSurfaceHit','PunchPropHit')
$ownClashes = Get-StringSet @('WeaponClash','ShieldClash')
if (!$ordinaryHits.SetEquals([string[]]$impact.handEventSuffixes) -or
    !$ownClashes.SetEquals([string[]]$impact.betweenLocalHands) -or
    $impact.minimumNormalSpeedMetersPerSecond -ne 2.6 -or $impact.requiresLocalStrike -ne $true -or
    $impact.appliesToPlayerHealthLoss -ne $false) { throw 'Invalid ordinary hand impact contract' }
foreach ($suffix in $ordinaryHits) {
    foreach ($side in 'LeftHand','RightHand') {
        if (($side + $suffix) -cnotin $contracts.activeEventNames) { throw "Missing ordinary impact event for $side + $suffix" }
    }
}
$contactSuffixes = Get-StringSet @('WeaponSurfaceHit','WeaponPropHit','PunchSurfaceHit','PunchPropHit',
    'ObjectBreak','DoorUnlatch','BellPull','RopeCut')
$previousSuffixes = Get-StringSet @($newSuffixes)
if (!$previousSuffixes.Remove('ZipLine')) { throw 'Missing the per-hand zip line route' }
$previousSuffixes.ExceptWith($contactSuffixes)
[void]$previousSuffixes.Add('BowDraw')
[void]$previousSuffixes.Add('WeaponDryFire')
[void]$previousSuffixes.Add('AttackCharge')
$actionSuffixes = Get-StringSet @('AttackCharge','PumpStroke','ReinsTurn','WeaponBind')
$actionIds = Get-StringSet @(foreach ($suffix in $actionSuffixes) {
    foreach ($side in 'LeftHand','RightHand') { $side + $suffix }
})
[void]$actionIds.Add('PlayerEarthShake')
if (!$actionSuffixes.IsSubsetOf($previousSuffixes) -or !$actionIds.SetEquals([string[]]$actionChange.addedEventNames)) {
    throw 'Incorrect sustained action migration'
}
$previousSuffixes.ExceptWith($actionSuffixes)
$contactIds = Get-StringSet @(foreach ($suffix in $contactSuffixes) {
    foreach ($side in 'LeftHand','RightHand') { $side + $suffix }
})
$currentAdded = Get-StringSet $releaseChange.addedEventNames
if (!$contactSuffixes.IsSubsetOf($newSuffixes) -or !$currentAdded.SetEquals($contactIds) -or $releaseChange.retiredEventNames.Count) {
    throw 'Incorrect contact and world interaction migration'
}
$bodyNames = Get-StringSet $contracts.bodyEventNames
$priorBodyNames = Get-StringSet @($bodyNames)
if ($priorBodyNames.Overlaps($zipRetired)) { throw 'Retired zip line route still declared as a current body event' }
$priorBodyNames.UnionWith($zipRetired)
$sharedActions = Get-StringSet $contracts.sharedActionEventNames
if (!$sharedActions.SetEquals([string[]]$drawChange.addedEventNames)) { throw 'Missing shared bow draw' }
if (!$priorBodyNames.Remove('PlayerFocusStart')) { throw 'Missing focus entry' }
if (!$priorBodyNames.Remove('PlayerEarthShake')) { throw 'Missing the earth shake route' }
if (!$priorBodyNames.Remove('PlayerHeartbeat')) { throw 'Missing the new heartbeat route' }
$slots = Get-StringSet $contracts.slotEventNames
$grabs = Get-StringSet $contracts.grabEventNames
if ($contracts.confirmedGrip.eventSet -cne 'grabEventNames' -or
    $contracts.confirmedGrip.selectBy -cne 'receivingHand' -or
    $contracts.confirmedGrip.alsoOnForcePullCatch -ne $true) { throw 'Invalid grab confirmation contract' }
$active = Get-StringSet $contracts.activeEventNames
$previousRetired = Get-StringSet $previous.retiredEventNames
$previousAdded = Get-StringSet $previous.addedEventNames
$retired = Get-StringSet $migration.retiredEventNames
$added = Get-StringSet $migration.addedEventNames
$retiredAll = Get-StringSet @($previousRetired)
$retiredAll.UnionWith($retired)
$retiredAll.UnionWith($zipRetired)
$retiredAll.UnionWith($gunRetired)
$retiredAll.UnionWith($poseRetired)
$retiredAll.UnionWith($drawRetired)
$retiredAll.UnionWith([string[]]$gloveChange.retiredEventNames)
$retiredAll.UnionWith($damageRetired)
$retiredAll.UnionWith([string[]]$hipChange.retiredEventNames)
$sharedSlots = [string[]]@('LegSlot','GloveSlot','BodySlot','ItemSlot','ScabbardSlot','GemRingSlot','GemQueueSlot')
$oldSlots = [string[]]@('BackSlot','WaistSlot')
$sideSlots = [string[]]@('LeftBackSlot','RightBackSlot','LeftWaistSlot','RightWaistSlot')
$expectedGrab = [string[]]@('LeftHandGrabItem','RightHandGrabItem')
$oldHandIds = [string[]]@('LeftHandGrab','RightHandGrab','LeftHandSlotStore','RightHandSlotStore','LeftHandSlotTake','RightHandSlotTake')
if (!$previousRetired.SetEquals($oldHandIds) -or !$previousRetired.IsSubsetOf($legacyNames) -or
    !$previousAdded.SetEquals([string[]]@($sharedSlots + $oldSlots + $expectedGrab))) {
    throw 'Incorrect 1.3.0 grab and slot migration'
}
$currentShared = @($sharedSlots | Where-Object { $_ -cnotin 'LegSlot','GloveSlot' })
if (!$retired.SetEquals($oldSlots) -or !$added.SetEquals($sideSlots) -or
    !$slots.SetEquals([string[]]@($currentShared + $sideSlots + @($gloveIds) + @($hipIds))) -or !$grabs.SetEquals($expectedGrab)) {
    throw 'Incorrect worn slot or receiving hand event set'
}
$outcomes = $zipChange.routing
foreach ($key in 'ordinaryGrab','takeIntoHand','store','ejectWithoutCatch','drawWithoutCatch') {
    $byHand = $key -in 'ordinaryGrab','takeIntoHand'
    $names = if ($byHand) { 'grabEventNames' } else { 'slotEventNames' }
    $axis = if ($byHand) { 'hand' } else { 'slot' }
    $verb = switch ($key) { 'ordinaryGrab' { $null } 'takeIntoHand' { 'take' } 'drawWithoutCatch' { 'take' } 'store' { 'store' } default { 'eject' } }
    $rule = $outcomes.$key
    if ($rule.eventSet -cne $names -or $rule.selectBy -cne $axis -or $rule.action -cne $verb) {
        throw "Invalid migration outcome: $key"
    }
}
$prior = Get-StringSet @($legacyNames)
foreach ($suffix in $previousSuffixes) {
    foreach ($side in 'LeftHand','RightHand') {
        if (!$prior.Add($side + $suffix)) { throw "Overlapping historical hand route: $side$suffix" }
    }
}
foreach ($name in $priorBodyNames) { if (!$prior.Add($name)) { throw "Overlapping historical body route: $name" } }
if ($prior.Count -ne $previous.fromActiveCount -or $prior.Overlaps($previousAdded)) { throw 'Incorrect 1.2.1 event catalog' }
$prior.ExceptWith($previousRetired)
$prior.UnionWith($previousAdded)
if ($prior.Count -ne $migration.fromActiveCount -or !$retired.IsSubsetOf($prior) -or $prior.Overlaps($added)) {
    throw 'Incorrect 1.3.0 event catalog'
}
$current = Get-StringSet @($prior)
$current.ExceptWith($retired)
$current.UnionWith($added)
if ($current.Count -ne $releaseChange.fromActiveCount -or $current.Overlaps($currentAdded)) { throw 'Incorrect 1.3.1 event catalog' }
$current.UnionWith($currentAdded)
if ($current.Count -ne $heartbeatChange.fromActiveCount -or !$current.Add('PlayerHeartbeat')) { throw 'Invalid heartbeat migration' }
if ($current.Count -ne $actionChange.fromActiveCount -or $current.Overlaps($actionIds)) { throw 'Invalid 1.4.8 event catalog' }
$current.UnionWith($actionIds)
if ($current.Count -ne $zipChange.fromActiveCount -or !$zipRetired.IsSubsetOf($current) -or $current.Overlaps($zipAdded)) {
    throw 'Invalid 1.4.9 event catalog'
}
$current.ExceptWith($zipRetired)
$current.UnionWith($zipAdded)
if ($current.Count -ne $gunChange.fromActiveCount -or !$gunRetired.IsSubsetOf($current)) { throw 'Invalid 1.4.11 gun event set' }
$current.ExceptWith($gunRetired)
if ($current.Count -ne $poseChange.fromActiveCount -or !$poseRetired.IsSubsetOf($current)) { throw 'Invalid 1.4.12 hand pose event set' }
$current.ExceptWith($poseRetired)
if ($current.Count -ne $focusChange.fromActiveCount -or !$current.Add("PlayerFocusStart")) { throw "Invalid focus migration" }
if ($current.Count -ne $drawChange.fromActiveCount -or !$drawRetired.IsSubsetOf($current) -or !$current.Add('BowDraw')) { throw 'Invalid bow draw migration' }
$current.ExceptWith($drawRetired)
if ($current.Count -ne $gloveChange.fromActiveCount -or !$current.Remove('GloveSlot') -or $current.Overlaps($gloveIds)) { throw 'Invalid worn glove migration' }
$current.UnionWith($gloveIds)
if ($current.Count -ne $damageChange.fromActiveCount -or !$current.Contains($direction.event) -or !$damageRetired.IsSubsetOf($current)) {
    throw 'Invalid single-template damage migration'
}
$current.ExceptWith($damageRetired)
if ($current.Count -ne $hipChange.fromActiveCount -or !$current.Remove('LegSlot') -or $current.Overlaps($hipIds)) {
    throw 'Invalid sided hip slot migration'
}
$current.UnionWith($hipIds)
if (!$active.SetEquals($current) -or $active.Count -ne $contracts.activeEventCount -or $active.Overlaps($retiredAll)) {
    throw 'Active event IDs do not equal the migrated historical contract'
}
$allRows = Import-Csv -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot 'Analysis/HapticEvents.csv')
$allRowsIds = Get-StringSet @($allRows | ForEach-Object { $_.'事件名' })
if (!$allRowsIds.SetEquals($active)) { throw 'Current CSV and SDK event contracts differ' }

# The published 1.2.0 table describes its original 62 additions, independent of later migrations.
$deltaFile = Join-Path $PSScriptRoot 'Analysis/HapticEvents-1.2.0.csv'
Assert-FileHash $deltaFile 'F6072AFC8D4836C364C785E2DB5A2AF16B77621499DB81FD57B02D23A8D54882'
$since110 = @('CrossbowLaunch','ElementalGunFire','ItemUse','LaserFire','SpellCast','StaffElementChange',
    'StaffEmpower','StormGunFire','WandCast','WandSummon','WeaponSkillActivate','WeaponSkillRelease')
$expectedDelta = Get-StringSet @($priorBodyNames)
foreach ($suffix in $previousSuffixes) {
    if ($suffix -cnotin $since110) {
        foreach ($side in 'LeftHand','RightHand') { [void]$expectedDelta.Add($side + $suffix) }
    }
}
$deltaNames = Get-StringSet @((Import-Csv -Encoding UTF8 -LiteralPath $deltaFile) | ForEach-Object { $_.'事件名' })
if ($deltaNames.Count -ne 62 -or !$deltaNames.SetEquals($expectedDelta)) { throw 'The 1.2.0 incremental catalog has changed' }
Write-Output "PASS contract: $($active.Count) active names, $($zipAdded.Count) hand zip line routes in 1.4.10, $($retiredAll.Count) historical retirements"
if ($ContractsOnly) { return }

if (!$GameDirectory) {
    $localPath = Join-Path $PSScriptRoot 'GameDirectory.local.txt'
    $GameDirectory = if (Test-Path -LiteralPath $localPath) {
        (Get-Content -LiteralPath $localPath -Raw -Encoding UTF8).Trim()
    } else {
        Join-Path $PSScriptRoot '..\..'
    }
}
if (!$GameDirectory -or !(Test-Path -LiteralPath (Join-Path $GameDirectory 'BepInEx\interop\Assembly-CSharp.dll'))) {
    throw 'Set -GameDirectory or GameDirectory.local.txt to the game folder with generated BepInEx interop files.'
}

# The game uses Unity v22 stripped little-endian serialized files. Locate real TextAssets via the object table.
# Read metadata first and seek straight to TextAsset records. The game file is only opened for reading.
if (!('BattleTalentAudit.TextAssets' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
namespace BattleTalentAudit {
    public static class TextAssets {
        public static Dictionary<string,byte[]> Read(string path, string[] wanted) {
            var names = new HashSet<string>(wanted, StringComparer.Ordinal);
            var result = new Dictionary<string,byte[]>(StringComparer.Ordinal);
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream)) {
                var header = reader.ReadBytes(48);
                if (header.Length != 48 || header[11] != 22 || header[16] != 0)
                    throw new InvalidDataException("Unsupported Unity asset header");
                long data = 0;
                for (int i = 32; i < 40; i++) data = checked(data * 256 + header[i]);
                while (reader.ReadByte() != 0) { }
                reader.ReadInt32();
                if (reader.ReadBoolean()) throw new InvalidDataException("Expected a stripped type tree");
                int[] classes = new int[reader.ReadInt32()];
                for (int i = 0; i < classes.Length; i++) {
                    classes[i] = reader.ReadInt32();
                    stream.Position += 19 + (classes[i] == 114 ? 16 : 0);
                }
                int count = reader.ReadInt32();
                stream.Position = (stream.Position + 3) & ~3L;
                byte[] table = reader.ReadBytes(checked(count * 24));
                if (table.Length != count * 24) throw new EndOfStreamException();
                for (int offset = 0; offset < table.Length; offset += 24) {
                    if (classes[BitConverter.ToInt32(table, offset + 20)] != 49) continue;
                    long start = checked(data + BitConverter.ToInt64(table, offset + 8));
                    long end = checked(start + BitConverter.ToUInt32(table, offset + 16));
                    stream.Position = start;
                    int nameSize = reader.ReadInt32();
                    if (nameSize < 0 || nameSize > end - stream.Position) throw new InvalidDataException("TextAsset name length");
                    string name = Encoding.UTF8.GetString(reader.ReadBytes(nameSize));
                    if (!names.Contains(name)) continue;
                    stream.Position = (stream.Position + 3) & ~3L;
                    int size = reader.ReadInt32();
                    if (size < 0 || size > end - stream.Position) throw new InvalidDataException(name + ": TextAsset length");
                    if (result.ContainsKey(name)) throw new InvalidDataException("Ambiguous TextAsset: " + name);
                    byte[] bytes = reader.ReadBytes(size);
                    if (bytes.Length != size) throw new EndOfStreamException(name);
                    result.Add(name, bytes);
                }
            }
            return result;
        }
    }
}
"@
}

Add-Type -Path (Join-Path $GameDirectory 'BepInEx\core\Mono.Cecil.dll')
$resolver = [Mono.Cecil.DefaultAssemblyResolver]::new()
$resolver.AddSearchDirectory((Resolve-Path -LiteralPath (Join-Path $GameDirectory 'BepInEx/core')).Path)
$resolver.AddSearchDirectory((Resolve-Path -LiteralPath (Join-Path $GameDirectory 'BepInEx/interop')).Path)
$options = [Mono.Cecil.ReaderParameters]::new()
$options.AssemblyResolver = $resolver
$mod = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $PSScriptRoot "bin\$Configuration\net6.0\BattleTalent_TrueGear.dll"), $options)
$game = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $GameDirectory 'BepInEx\interop\Assembly-CSharp.dll'))
try {
    if ($mod.Name.Version.ToString(3) -cne $contracts.modVersion) { throw 'Plugin build version differs from its event contract' }
    $plugin = $mod.MainModule.GetType('BattleTalent_TrueGear.Plugin')
    $targets = @{}
    $literals = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($method in $plugin.Methods) {
        foreach ($ins in $method.Body.Instructions) {
            if ($ins.OpCode.Name -eq 'ldstr') { [void]$literals.Add([string]$ins.Operand) }
        }
        $patch = @($method.CustomAttributes | Where-Object { $_.AttributeType.FullName -eq 'HarmonyLib.HarmonyPatch' })
        if (!$patch.Count) { continue }
        if ($patch.Count -ne 1) { throw "Ambiguous patch declaration on $($method.Name)" }
        $arguments = $patch[0].get_ConstructorArguments()
        $type = $game.MainModule.GetType($arguments[0].Value.FullName)
        if (!$type) { throw "Unknown target type on $($method.Name)" }
        $candidates = @($type.Methods | Where-Object Name -CEQ $arguments[1].Value)
        if ($arguments.Count -gt 2) {
            $params = @($arguments[2].Value | ForEach-Object { $_.Value.FullName })
            if ($arguments.Count -ge 4) {
                $variations = @($arguments[3].Value)
                if ($variations.Count -ne $params.Count) { throw "Invalid argument variations on $($method.Name)" }
                for ($i = 0; $i -lt $params.Count; $i++) {
                    switch ([int]$variations[$i].Value) {
                        0 { }
                        1 { $params[$i] += '&' }
                        2 { $params[$i] += '&' }
                        3 { $params[$i] += '*' }
                        default { throw "Unknown Harmony argument kind" }
                    }
                }
            }
            $candidates = @($candidates | Where-Object {
                (($_.Parameters | ForEach-Object { $_.ParameterType.FullName }) -join ',') -ceq ($params -join ',')
            })
        }
        if ($candidates.Count -ne 1) { throw "Missing or ambiguous target for $($method.Name)" }
        $original = $candidates[0]
        foreach ($parameter in $method.Parameters) {
            $actual = $parameter.ParameterType.FullName.TrimEnd('&')
            if ($parameter.Name -eq '__instance') {
                $t = $type
                while ($t -and $t.FullName -cne $actual) { $t = $game.MainModule.GetType($t.BaseType.FullName) }
                if (!$t) { throw "Invalid __instance on $($method.Name)" }
            } elseif ($parameter.Name -eq '__result') {
                if ($actual -cne $original.ReturnType.FullName.TrimEnd('&')) { throw "Invalid __result on $($method.Name)" }
            } elseif ($parameter.Name -eq '__exception') {
                if ($actual -cne 'System.Exception') { throw "Invalid __exception on $($method.Name)" }
            } elseif ($parameter.Name -match '^__(\d+)$') {
                $i = [int]$Matches[1]
                if ($i -ge $original.Parameters.Count -or $actual -cne $original.Parameters[$i].ParameterType.FullName.TrimEnd('&')) {
                    throw "Invalid injected argument $($parameter.Name) on $($method.Name)"
                }
            }
        }
        $key = $original.FullName
        if (!$targets.ContainsKey($key)) { $targets[$key] = @() }
        $targets[$key] += $method
    }
    # The assist flag is consumed before DoDamage. Check that both release routes and that consumption remain hooked.
    foreach ($required in @(
        'System.Void CrossLink.Actor/ThrowData::ThrowItem(UnityEngine.Vector3,CrossLink.FullCharacterControl)',
        'System.Void CrossLink.ActionShootIBData::ShootInteractBase(CrossLink.InteractBase,CrossLink.BowBase)',
        'System.Void CrossLink.InteractBase::MarkThrowAssistByNpc(System.Single)',
        'System.Void CrossLink.InteractBase::ClearThrowAssistByNpc()'
    )) {
        if (!$targets.ContainsKey($required)) { throw "Missing NPC physical projectile hook: $required" }
    }
    foreach ($key in $targets.Keys) {
        $states = @($targets[$key] | ForEach-Object { $_.Parameters } | Where-Object Name -eq '__state')
        $stateTypes = @($states | ForEach-Object { $_.ParameterType.FullName.TrimEnd('&') } | Sort-Object -Unique)
        if ($stateTypes.Count -gt 1 -or ($states.Count -gt 0 -and !($states | Where-Object { $_.ParameterType.IsByReference }))) {
            throw "Unpaired or incompatible Harmony state at $key"
        }
    }

    foreach ($required in @(
        'System.Void CrossLink.ZipLineRope::UpdateSlidingJoints(CrossLink.InteractCharacter)',
        'System.Void CrossLink.InteractCharacter::ExitZipLineState()',
        'System.Void CrossLink.ArrowPuller::UpdatePull()',
        'System.Void CrossLink.InteractHand::HapticPulse(System.Single)',
        'System.Void CrossLink.InteractHand::HapticPulse(UnityEngine.AnimationCurve,System.Single,System.Single)',
        'System.Void CrossLink.BeastMountController::TargetTurningSteeringUpdate(CrossLink.BeastMountController/ReinsSteeringInput)',
        'System.Void CrossLink.Network.NetworkWeaponDuel::UpdateDuelJoint()',
        'System.Void CrossLink.InteractCharacter/ShakeCharacterAction::Execute(CrossLink.ScheduleState)',
        'System.Void CrossLink.InteractTrigger::Update()',
        'System.Single CrossLink.InteractTrigger::GetChargeEndTime()'
    )) {
        if (!$targets.ContainsKey($required)) { throw "Missing sustained action hook: $required" }
    }

    if ($targets.ContainsKey('System.Boolean CrossLink.InteractHand::IsChargeAttackPose(System.Boolean)')) {
        throw 'Unexpected hook on the retired attack pose'
    }
    $stages = Get-StringSet $contracts.skillStages
    $edges = Get-StringSet $contracts.triggerEdges
    if ($edges.Count -ne 0) { throw 'Raw trigger input must be silent' }
    foreach ($side in 'LeftHand','RightHand') { if (!$literals.Contains($side)) { throw "Missing compiled hand prefix: $side" } }
    $jsonFile = Join-Path $PSScriptRoot 'ScriptObservations.json'
    $rules = @(Get-Content -Raw -Encoding UTF8 -LiteralPath $jsonFile | ConvertFrom-Json)
    $moduleNames = Get-StringSet $rules.module
    $resource = @($mod.MainModule.Resources | Where-Object Name -CEQ 'BattleTalent_TrueGear.ScriptObservations.json')
    if ($resource.Count -ne 1) { throw 'Missing or ambiguous embedded observation rules' }
    $stream = $resource[0].GetResourceStream()
    try { $embeddedHash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
    Assert-FileHash $jsonFile $embeddedHash
    $assetFile = Join-Path $GameDirectory 'BattleTalent_Data\resources.assets'
    $textAssets = [BattleTalentAudit.TextAssets]::Read((Resolve-Path -LiteralPath $assetFile).Path, [string[]]$rules.module)
    $luaSuffixes = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $sustainedSuffixes = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $controllerModules = Get-StringSet @()
    $propulsionModules = Get-StringSet @()
    $operatingHandRoutes = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $nEdits = 0
    # Execute the embedded, managed-only rule rewriter. No plugin or game entry point is instantiated.
    $compiled = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($mod.MainModule.FileName))
    $scriptType = $compiled.GetType('BattleTalent_TrueGear.ScriptObservations', $true)
    $binding = [Reflection.BindingFlags]'Static,NonPublic'
    $rewrite = $scriptType.GetMethod('Rewrite', $binding)
    if (!$rewrite) { throw 'Missing compiled Lua rewriter' }
    foreach ($rule in $rules) {
        if (!$textAssets.ContainsKey($rule.module)) { throw "Missing TextAsset: $($rule.module)" }
        $bytes = $textAssets[$rule.module]
        $stream = [IO.MemoryStream]::new($bytes)
        try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
        if ($hash -ne $rule.sha256) { throw "Game Lua bytes differ: $($rule.module)" }
        $code = [Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xFEFF).Replace("`r`n","`n")
        if (!$rule.edits.Count) { throw "No observations for $($rule.module)" }
        foreach ($edit in $rule.edits) {
            if ($edit.replace.Contains('btObserve(')) { [void]$propulsionModules.Add($rule.module) }
            if ($edit.replace.Contains('btControllerPulse(')) {
                [void]$controllerModules.Add($rule.module)
                if (!$edit.find.Contains('HapticPulse(') -or $edit.replace.IndexOf('HapticPulse(') -gt $edit.replace.IndexOf('btControllerPulse(')) {
                    throw "Continuous feedback lacks an original controller request: $($rule.module)"
                }
            }
            $i = $code.IndexOf($edit.find, [StringComparison]::Ordinal)
            if (!$edit.find -or $i -lt 0 -or $code.IndexOf($edit.find, $i + 1, [StringComparison]::Ordinal) -ge 0) {
                throw "Absent or ambiguous observation anchor: $($rule.module)"
            }
            $code = $code.Remove($i, $edit.find.Length).Insert($i, $edit.replace)
            $nEdits++
            foreach ($match in [regex]::Matches($edit.replace, '\bbt(?:(?:Sustain)?Report\(\s*self|HandPulse\(\s*self\s*,\s*\w+)\s*,\s*[''"]([A-Za-z][A-Za-z0-9]*)[''"](?:\s*,\s*self\.ib)?\s*\)')) {
                [void]$luaSuffixes.Add($match.Groups[1].Value)
            }
            foreach ($match in [regex]::Matches($edit.replace, '\bbt(?:SustainReport\(\s*self|HandPulse\(\s*self\s*,\s*\w+)\s*,\s*[''"]([A-Za-z][A-Za-z0-9]*)[''"](?:\s*,\s*self\.ib)?\s*\)')) {
                [void]$sustainedSuffixes.Add($match.Groups[1].Value)
            }
            foreach ($match in [regex]::Matches($edit.replace, '\broutes\.(__[A-Za-z]+)\(')) {
                [void]$operatingHandRoutes.Add($match.Groups[1].Value)
            }
        }
        $result = $rewrite.Invoke($null, [object[]]@([string]$rule.module, $bytes))
        if ($null -eq $result -or ![Text.Encoding]::UTF8.GetString($result).EndsWith($code, [StringComparison]::Ordinal)) {
            throw "Production rewrite differs from validated edits: $($rule.module)"
        }
        $bad = [byte[]]$bytes.Clone()
        $bad[0] = $bad[0] -bxor 1
        if ($null -ne $rewrite.Invoke($null, [object[]]@([string]$rule.module, $bad))) {
            throw "Production rewrite accepted a changed source: $($rule.module)"
        }
    }

    $pullRoutes = @{
        ArrowPullerScript = 'BowDraw'; CrossBowPullerScript = 'BowDraw'
        CrossBowConnectPullerScript = 'BowDraw'
    }
    $pump = ($rules | Where-Object module -CEQ 'ForestockScript').edits
    if ($controllerModules.Contains('ForestockScript') -or
        $pump.find -cnotcontains 'function Forestock:LoadPointAction()' -or
        $pump.find -cnotcontains 'function Forestock:LoadCompleted()') {
        throw 'Shotgun pump must use the rear and front stops'
    }
    foreach ($module in $pullRoutes.Keys) {
        $pullRule = @($rules | Where-Object module -CEQ $module)
        $observations = ($pullRule.edits.replace -join "`n")
        # The linked crossbow overrides UpdatePull and inherits CrossBowPullerScript's exit.
        $exitModule = if ($module -ceq 'CrossBowConnectPullerScript') { 'CrossBowPullerScript' } else { $module }
        $exitRule = $rules | Where-Object module -CEQ $exitModule
        $exitEdits = $exitRule.edits.replace -join "`n"
        if ($pullRule.Count -ne 1 -or !$controllerModules.Contains($module) -or
            !$observations.Contains("btHandPulse(self, hand, '$($pullRoutes[$module])', self.ib)") -or
            !$exitEdits.Contains("btEndController(self, 'PullMotion')")) {
            throw "Missing pull-hand ownership, event or release observation: $module"
        }
    }

    foreach ($noise in 'TriggerDown','TriggerUp','SkillClose','SkillChargeRelease','SpellActivate','ItemSkillActivate','SkillChargeBegin','SkillChargeReady','SkillChargeCancel') {
        if ($literals.Contains($noise)) { throw "Unexpected raw input or generic skill-stage output: $noise" }
    }
    $registeredSuffixes = $scriptType.GetField('Suffixes', $binding).GetValue($null)
    if ($contracts.sustainedSkills.eligibility -ne 'sustainedControllerHapticsDuringLocalUse' -or
        !$controllerModules.SetEquals([string[]]$contracts.sustainedSkills.controllerPulseModules) -or
        !$propulsionModules.SetEquals([string[]]@($contracts.sustainedSkills.propulsionModule))) {
        throw 'Controller-haptic sources differ from the event contract'
    }
    if (!$luaSuffixes.SetEquals([string[]]$registeredSuffixes)) { throw 'Compiled Lua callback routes differ from reports in source' }
    if ($sustainedSuffixes.Count -eq 0 -or !$sustainedSuffixes.SetEquals([string[]]$scriptType.GetField('SustainedSuffixes', $binding).GetValue($null))) {
        throw 'Compiled continuous callbacks differ from reports in source'
    }
    # SelfieCamTrigger appends this actual game enum to its diagnostic prefix.
    if ($literals.Contains('CameraMode')) {
        $followModes = $game.MainModule.GetType('CrossLink.SelfieCamTrigger/FollowMode')
        foreach ($field in $followModes.Fields | Where-Object HasConstant) {
            [void]$literals.Add('CameraMode' + $field.Name)
        }
    }
    foreach ($name in $legacyNames) {
        if ($retiredAll.Contains($name)) { continue }
        $token = $name -creplace '^(LeftHand|RightHand)', ''
        if (!$literals.Contains($token) -and !$luaSuffixes.Contains($token)) { throw "Missing compiled legacy route: $name" }
    }
    foreach ($suffix in $luaSuffixes) {
        $existingPair = $active.Contains("LeftHand$suffix") -and $active.Contains("RightHand$suffix")
        if (!$newSuffixes.Contains($suffix) -and !$existingPair -and !$sharedActions.Contains($suffix)) { throw "Undeclared Lua report: $suffix" }
    }
    foreach ($suffix in $newSuffixes) {
        $compiledPair = $literals.Contains("LeftHand$suffix") -and $literals.Contains("RightHand$suffix")
        if (!$luaSuffixes.Contains($suffix) -and !$literals.Contains($suffix) -and !$compiledPair) {
            throw "Missing new event route: $suffix"
        }
        foreach ($side in 'LeftHand','RightHand') {
            if ($legacyNames.Contains($side + $suffix)) { throw "New Mod event overlaps r1: $side$suffix" }
        }
    }
    # A confirmed special release has a single public log row and a single SDK dispatch.
    foreach ($result in 'AfterWeaponResult','EndWeaponVolley','CloseSpecialContact','ReturnSpearThrowFinished',
        'BloodBulletFinished','SpearSprintResultFinished','ElementalSlashFinished','DragonwingStateFinished','DragonwingUltimateFinished') {
        $il = @($plugin.Methods | Where-Object Name -ceq $result | ForEach-Object { $_.Body.Instructions })
        $calls = @($il | Where-Object { $_.OpCode.Name -in 'call','callvirt' } | ForEach-Object { $_.Operand.Name })
        if (@($calls | Where-Object { $_ -ceq 'SkillEvent' }).Count -ne 1 -or
            'SkillStage' -cin $calls -or 'LogInfo' -cin $calls -or 'WeaponSkillRelease' -cnotin @($il | ForEach-Object Operand)) {
            throw "Special release must produce only the shared event: $result"
        }
    }
    foreach ($stage in $stages) {
        if (!$literals.Contains($stage) -and !$luaSuffixes.Contains($stage)) { throw "Missing stage: $stage" }
    }
    foreach ($name in $sharedActions) {
        if (!$active.Contains($name) -or !$literals.Contains($name) -or !$luaSuffixes.Contains($name)) { throw "Missing shared action route: $name" }
    }
    foreach ($name in $bodyNames) {
        if (!$name.StartsWith('Player') -or !$literals.Contains($name) -or $legacyNames.Contains($name)) {
            throw "Missing or conflicting body event route: $name"
        }
    }
    foreach ($alias in $operatingHandRoutes) {
        if (!$literals.Contains($alias)) { throw "A Lua operating-hand delegate has no compiled registration: $alias" }
    }
    # Harmony target names live in custom attributes. Check actual executable IL strings separately.
    foreach ($retiredId in $retiredAll) {
        if ($literals.Contains($retiredId)) { throw "Compiled code contains retired event ID: $retiredId" }
    }
    foreach ($suffix in 'Grab','SlotStore','SlotTake','WeaponDryFire','AttackCharge') {
        if ($literals.Contains($suffix) -or $luaSuffixes.Contains($suffix)) { throw "Compiled or Lua route contains retired hand suffix: $suffix" }
    }
    foreach ($name in $slots) {
        if (!$literals.Contains($name)) { throw "Missing compiled location route: $name" }
    }
    foreach ($id in $grabs) {
        if (!$literals.Contains($id) -and !$literals.Contains('GrabItem')) { throw "Missing compiled grab route: $id" }
    }
    # Invoke the production string classifier without creating a Unity object or starting the plugin.
    foreach ($assembly in 'BepInEx.Core','Il2CppInterop.Runtime','BepInEx.Unity.IL2CPP') {
        [void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath (Join-Path $GameDirectory "BepInEx/core/$assembly.dll")).Path)
    }
    foreach ($assembly in 'Il2Cppmscorlib','UnityEngine.CoreModule','UnityEngine.PhysicsModule','Mirror','Assembly-CSharp') {
        [void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath (Join-Path $GameDirectory "BepInEx/interop/$assembly.dll")).Path)
    }
    $routeAssembly = [Reflection.Assembly]::LoadFrom($mod.MainModule.FileName)
    $routeType = $routeAssembly.GetType('BattleTalent_TrueGear.Plugin', $true)
    $strike = $routeType.GetMethod('StrongOrdinaryImpact', $binding)
    $strikeSpeed = $routeType.GetField('OrdinaryHitSpeed', $binding).GetRawConstantValue()
    if (!$strike -or $strikeSpeed -ne [single]$impact.minimumNormalSpeedMetersPerSecond) {
        throw 'Compiled impact speed differs from the event contract'
    }
    foreach ($sample in @(
        @(0.3,0.3,0,$false), @(2.59,5,0,$false), @(5,2.59,0,$false), @(2.6,2.6,0,$true),
        @(5,5,5,$false), @(6,6,3,$true), @(4,1,-4,$false), @([single]::NaN,5,0,$false)
    )) {
        $speedArgs = [object[]]@([single]$sample[0], [single]$sample[1], [single]$sample[2])
        if ($strike.Invoke($null,$speedArgs) -ne $sample[3]) { throw "Incorrect impact decision for $speedArgs" }
    }
    Write-Output 'PASS ordinary impact strength: eight contact speed, body motion and threshold cases'
    $cadence = $routeType.GetMethod('SustainedPulseDue', $binding)
    $interval = $routeType.GetField('SustainedSkillInterval', $binding).GetRawConstantValue()
    if ($contracts.sustainedSkills.intervalMilliseconds -ne 80 -or $interval * 1000 -ne $zip.intervalMilliseconds -or !$cadence) {
        throw 'Incorrect sustained skill interval'
    }
    $next = [double]0
    foreach ($sample in @(@(10.000,$true),@(10.040,$false),@(10.084,$true),@(10.151,$false),@(10.161,$true),@(10.950,$true),@(10.951,$false),@(11.025,$false),@(11.032,$true))) {
        $argsForPulse = [object[]]@($next, [double]$sample[0])
        if ($cadence.Invoke($null,$argsForPulse) -ne $sample[1]) { throw "Incorrect sustained pulse at $($sample[0])" }
        $next = $argsForPulse[0]
    }
    Write-Output 'PASS sustained skill clock: 80 ms, frame quantization, no catch-up burst'
    $zipSample = $routeType.GetMethod('ZipLineHandPulseDue', $binding)
    $resetZip = $routeType.GetMethod('ResetZipLineTravel', $binding)
    if (!$zipSample -or !$resetZip) { throw 'Missing compiled per-hand zip line decision or reset' }
    function Test-ZipSample([int]$hand, [int]$rope, [int]$support, [single]$position, [double]$now,
                            [bool]$parked=$false, [double]$fixedTime=$now, [int]$frame=([Math]::Round(100 * $now))) {
        $zipSample.Invoke($null, [object[]]@($hand,[IntPtr]::new(1),[IntPtr]::new($rope),[IntPtr]::new($support),
            $position,$now,$fixedTime,[double]0.02,$frame,$parked))
    }
    try {
        $resetZip.Invoke($null, $null)
        if (Test-ZipSample 1 2 0 0 0.90) { throw 'A hand without zip line support emitted a pulse' }
        foreach ($hand in 0,1) {
            if (!(Test-ZipSample $hand 2 3 0 1.0)) { throw "Missing boarding pulse on hand $hand" }
            if (Test-ZipSample $hand 2 3 0 1.0) { throw "Duplicate boarding pulse on hand $hand" }
        }
        $times = @(for ($i=1; $i -le 50; $i++) {
            $time = 1.0 + 0.02 * $i
            $right = Test-ZipSample 0 2 3 (0.002 * $i) $time
            $left = Test-ZipSample 1 2 3 (0.002 * $i) $time
            if ($right -ne $left) { throw 'Identically supported hands did not receive the same travel pulse' }
            if ($left) { $time }
        })
        if ($times.Count -lt 10 -or $times.Count -gt 13) { throw 'Slow continuous travel did not sustain pulses' }
        for ($i=1; $i -lt $times.Count; $i++) {
            $gap = $times[$i] - $times[$i-1]
            if ($gap -lt 0.039 -or $gap -gt 0.101) { throw "Irregular zip line cadence: $gap" }
        }
        for ($i=1; $i -le 30; $i++) {
            if (Test-ZipSample 1 2 3 (0.1 + ($i % 2) * 0.002) (2.0 + 0.02 * $i)) { throw 'Stationary jitter produced a pulse' }
        }
        if ((Test-ZipSample 1 2 3 1.5 4.0) -or (Test-ZipSample 1 2 3 1.8 4.02 $true)) {
            throw 'Pause or parked motion produced a pulse'
        }
        if (!(Test-ZipSample 1 4 5 0 4.1)) { throw 'Missing boarding pulse on a new rope' }
        if (Test-ZipSample 1 4 0 0 4.12) { throw 'Releasing the rope produced a pulse' }
        if (!(Test-ZipSample 1 4 5 0 4.14)) { throw 'Re-gripping the rope produced no boarding pulse' }
        $resetZip.Invoke($null, $null)
        if (!(Test-ZipSample 1 7 9 0 5.0 $true) -or (Test-ZipSample 1 7 9 0.1 5.1 $true)) {
            throw 'A parked carriage should give exactly one boarding pulse'
        }
        if (!(Test-ZipSample 0 7 9 0.1 5.1 $true) -or (Test-ZipSample 1 7 9 0.1 5.12 $true)) {
            throw 'Joining with the other hand changed the first hand state'
        }
        if ((Test-ZipSample 0 7 0 0.1 5.11 $false 5.11 510) -or
            (Test-ZipSample 0 8 10 0 5.12 $false 5.12 510)) {
            throw 'A same-frame transfer produced a second pulse on one hand'
        }
        Write-Output 'PASS zip line: two independent hands, boarding, sustained travel, jitter, pause, parking, release and transfer'
    } finally { $resetZip.Invoke($null, $null) }
    $advance = $routeType.GetMethod('AdvanceHeartbeat', $binding)
    if (!$advance) { throw 'Missing heartbeat sample cursor' }
    $cursor = -1
    # Two pairs in one clip, one muted transient, then one wrap. Repeated samples must stay silent.
    foreach ($beat in @(
        @(0,$true,$true), @(200,$true,$false), @(4000,$true,$false), @(14000,$true,$true),
        @(14100,$true,$false), @(44150,$false,$false), @(44200,$true,$false), @(58500,$true,$true),
        @(76000,$true,$false), @(120,$true,$true), @(150,$true,$false)
    )) {
        $argsForBeat = [object[]]@([int]$cursor,[int]$beat[0],$true,[bool]$beat[1])
        if ($advance.Invoke($null,$argsForBeat) -ne $beat[2]) { throw "Unexpected heartbeat at sample $($beat[0])" }
        $cursor = $argsForBeat[0]
    }
    Write-Output 'PASS heartbeat: sample positions, muted beat, repeated samples and loop wrap'
    $wornRoute = $routeType.GetMethod('WornSlotRoute', $binding, $null, [type[]]@([string]), $null)
    if (!$wornRoute) { throw 'Missing compiled body slot location classifier' }
    $bodySlots = [ordered]@{
        Slot_BackLeft = 'LeftBackSlot'; Slot_BackRight = 'RightBackSlot'
        Slot_SideLeft = 'LeftWaistSlot'; Slot_SideRight = 'RightWaistSlot'
        Slot_LegLeft = 'LeftHipSLot'; Slot_LegRight = 'RightHipSLot'
        Slot_HandLeft = 'LeftGloveSlot'; Slot_HandRight = 'RightGloveSlot'
    }
    foreach ($key in $bodySlots.Keys) {
        if ($wornRoute.Invoke($null,[object[]]@($key)) -cne $bodySlots[$key]) { throw "Incorrect worn slot mapping: $key" }
    }
    foreach ($key in @($null, 'AnUnknownBodySlot')) {
        if ($wornRoute.Invoke($null,[object[]]@(,$key)) -cne 'BodySlot') { throw 'Incorrect worn slot fallback' }
    }
    $gloveRoute = $routeType.GetMethod('GloveSlotEvent', $binding)
    $slotActionType = $gloveRoute.GetParameters()[1].ParameterType
    # Exercise the dispatch used after a successful transfer. Keep SDK work queued locally.
    $reportTypes = [type[]]@([string], $slotActionType, [string], [string], [string])
    $reportSlot = $routeType.GetMethod('ReportSlotTransition', $binding, $null, $reportTypes, $null)
    $feedbackField = $routeType.GetField('feedback', $binding)
    $previousFeedback = $feedbackField.GetValue($null)
    $instance = [Reflection.BindingFlags]'NonPublic,Instance'
    $log = [BepInEx.Logging.ManualLogSource]::new('Offline hip slot verification')
    $offline = [Activator]::CreateInstance($feedbackField.FieldType,$instance,$null,[object[]]@($log),$null)
    try {
        $feedbackField.FieldType.GetField('ready',$instance).SetValue($offline,$true)
        $queue = $feedbackField.FieldType.GetField('pending',$instance).GetValue($offline)
        $feedbackField.SetValue($null,$offline)
        foreach ($native in 'Slot_LegLeft','Slot_LegRight') {
            $hip = $wornRoute.Invoke($null,[object[]]@($native))
            foreach ($hand in 'LeftHand','RightHand') {
                foreach ($action in 'Store','Eject','Take') {
                    $argsForSlot = [object[]]@($hand,[Enum]::Parse($slotActionType,$action),'Item',$native,$hip)
                    $reportSlot.Invoke($null,$argsForSlot)
                    if ($queue.Count -ne 1 -or $queue.Take().Item1 -cne $bodySlots[$native]) {
                        throw "Incorrect hip request: $hand $action $native"
                    }
                }
            }
        }
    } finally {
        $feedbackField.SetValue($null,$previousFeedback)
        $log.Dispose()
    }
    # The next step of a successful catch needs a live native grip. Audit the compiled handoff:
    # ReportSlotTransition forwards its hand, and PublishGrip uses the confirmed receipt's side.
    $reportIL = ($plugin.Methods | Where-Object {
        $_.Name -ceq 'ReportSlotTransition' -and $_.Parameters[2].ParameterType.FullName -ceq 'System.String'
    }).Body.Instructions
    $grabCall = @($reportIL | Where-Object { $_.Operand.Name -ceq 'PublishSlotGrab' })
    $gripName = @(($plugin.Methods | Where-Object Name -ceq 'PublishGrip').Body.Instructions |
        Where-Object { $_.OpCode.Name -ceq 'ldstr' -and $_.Operand -ceq 'GrabItem' })
    if ($grabCall.Count -ne 1 -or $grabCall[0].Previous.Previous.OpCode.Name -cne 'ldarg.0' -or
        $gripName.Count -ne 1 -or $gripName[0].Previous.Operand.Name -cne 'Side' -or
        $gripName[0].Next.Operand.Name -cne 'Concat') { throw 'Slot catch no longer feeds the receiving hand into GrabItem' }
    Write-Output 'PASS hip slots: 12 single SDK queue destinations, same-side and cross-hand; receiving-hand GrabItem IL audited'
    # A headless process has no native hand or attach point. Supply its confirmed receipt in a
    # memory-only copy, keeping the compiled slot dispatch, receipt deduplication and SDK queue.
    $fixture = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($mod.MainModule.FileName)
    $stream = [IO.MemoryStream]::new()
    try {
        $type = $fixture.MainModule.GetType('BattleTalent_TrueGear.Plugin')
        $lookup = $type.Methods | Where-Object Name -ceq 'PublishSlotGrab'
        $sendGrip = $type.Methods | Where-Object Name -ceq 'PublishGrip'
        $receipts = $type.Fields | Where-Object Name -ceq 'confirmedGrips'
        $sideIndex = $type.Methods | Where-Object Name -ceq 'SlotSideIndex'
        $lookup.Body = [Mono.Cecil.Cil.MethodBody]::new($lookup)
        $il = $lookup.Body.GetILProcessor()
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ldsfld, $receipts)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ldarg_0)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Call, $sideIndex)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ldelem_Ref)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ldarg_1)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Call, $sendGrip)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ret)
        # Fixture items have no native display object. Resolve the game's Unity null checks as CLR null checks.
        foreach ($ins in $sendGrip.Body.Instructions) {
            if ($ins.Operand.Name -ceq 'op_Inequality' -and
                $ins.Operand.DeclaringType.FullName -ceq 'UnityEngine.Object' -and
                $ins.Previous.OpCode.Name -ceq 'ldnull') {
                $ins.OpCode = [Mono.Cecil.Cil.OpCodes]::Cgt_Un
                $ins.Operand = $null
            }
        }
        $fixture.Write($stream)
        $slotType = [Reflection.Assembly]::Load($stream.ToArray()).GetType($type.FullName, $true)
    } finally { $stream.Dispose(); $fixture.Dispose() }
    $slotEnum = $slotType.GetNestedType('SlotAction', [Reflection.BindingFlags]::NonPublic)
    $receiptType = $slotType.GetNestedType('GripReceipt', [Reflection.BindingFlags]::NonPublic)
    $held = $slotType.GetField('confirmedGrips',$binding).GetValue($null)
    $testSideIndex = $slotType.GetMethod('SlotSideIndex',$binding)
    $testReport = $slotType.GetMethod('ReportSlotTransition',$binding,$null,
        [type[]]@([string],$slotEnum,[string],[string],[string]),$null)
    $testField = $slotType.GetField('feedback',$binding)
    $testLog = [BepInEx.Logging.ManualLogSource]::new('Offline slot extraction')
    $sink = [Activator]::CreateInstance($testField.FieldType,$instance,$null,[object[]]@($testLog),$null)
    try {
        $testField.SetValue($null,$sink)
        $testField.FieldType.GetField('ready',$instance).SetValue($sink,$true)
        $requests = $testField.FieldType.GetField('pending',$instance).GetValue($sink)
        $takeRoutes = @($bodySlots.Values) + @('BodySlot','ItemSlot','GemRingSlot','GemQueueSlot','ScabbardSlot')
        $cases = 0
        foreach ($route in $takeRoutes) {
            foreach ($hand in 'LeftHand','RightHand') {
                foreach ($alreadyHeld in $false,$true) {
                    $grip = [Activator]::CreateInstance($receiptType,$instance,$null,[object[]]@($null,$hand,$null),$null)
                    $receiptType.GetField('Published',$instance).SetValue($grip,$alreadyHeld)
                    $receiptType.GetField('ItemGrip',$instance).SetValue($grip,$true)
                    $held.SetValue($grip,$testSideIndex.Invoke($null,[object[]]@($hand)))
                    $testReport.Invoke($null,[object[]]@($hand,[Enum]::Parse($slotEnum,'Grab'),'Item','Slot',$route))
                    $expected = @(if ($route.EndsWith('GloveSlot')) { $route+'Output' } else { $route })
                    if (!$alreadyHeld) { $expected += $hand+'GrabItem' }
                    $actual = @(while ($requests.Count) { $requests.Take().Item1 })
                    if (($actual -join ',') -cne ($expected -join ',')) {
                        throw "Bad take sequence for $route with $hand (previously held=$alreadyHeld): $actual"
                    }
                    $cases++
                }
            }
        }
        Write-Output "PASS slot extraction: $cases confirmed-catch SDK queue sequences; fresh grip or already-held item, both receiving hands"
    } finally { $testField.SetValue($null,$null); $testLog.Dispose() }
    foreach ($side in 'Left','Right') {
        foreach ($action in 'Store','Grab','Eject','Take') {
            $verb = if ($action -eq 'Store') { 'Input' } else { 'Output' }
            $argsForSlot = [object[]]@("${side}GloveSlot", [Enum]::Parse($slotActionType, $action))
            if ($gloveRoute.Invoke($null,$argsForSlot) -cne "${side}GloveSlot$verb") { throw "Incorrect glove event: $side $action" }
        }
    }
    $targets.Keys | Sort-Object
    Write-Output "PASS Harmony: $($targets.Count) distinct exact targets"
    Write-Output "PASS routing: $($active.Count) active IDs, $($slots.Count) location routes, 10 worn-slot mapping cases, $($grabs.Count) ordinary grab IDs, $($stages.Count) stages, $($edges.Count) trigger edges"
    Write-Output "PASS Lua: $($moduleNames.Count) embedded module rules, $nEdits unique edits applied to the installed TextAssets"
}
finally { $mod.Dispose(); $game.Dispose(); $resolver.Dispose() }
