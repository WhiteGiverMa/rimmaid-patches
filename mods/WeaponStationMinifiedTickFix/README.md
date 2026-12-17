# 武器基站：打包后停止运转（RimWorld 1.7）

**1.0.0** · `whitegiver.weaponstation.minifiedtickfix`。放在 Harmony（`brrainz.harmony`）和
[Weapon Station](https://steamcommunity.com/sharedfiles/filedetails/?id=3807251471)
（`Vortex.WeaponStation`）之后。Combat Extended 可选。可中途启用，禁用并重启即可回退，无存档字段。

## 现象与修复

卸载基站、把它留在箱子里存读档，日志会反复出现 `Exception ticking MinifiedThing`，
异常点是 `WeaponStation.CompInternalBattery.CompTick()`。RimWorld 1.7 会通过
`ThingOwner.DoTick()` 继续 tick 箱内的建筑。箱子在地图上，内层基站却未 `Spawned`：

- 读档时内层建筑不走 `PostSpawnSetup`。电池只保存 `_storedPower`，没有重建 `_powerComp`，
  读取 `_powerComp.PowerOn` 时抛 `NullReferenceException`。
- 刚卸载、还没读档时，电源引用可能仍有效，电池继续放电。有待安装武器时，基站还会
  访问空的 `Map.designationManager`。只判空电源不能覆盖这两条路径。

普通版 `WeaponStation.Building_WeaponStation` 和 CE 版
`WeaponStation_CE.Building_WeaponStationCE` 分别继承 `Building_TurretGun` 和
`Building_TurretGunCE`，各自的 `Tick()` 都先调用 `ResetConsumedWeapon()`，再调用基类。
补丁对这两个覆写分别安装同一 Harmony Prefix：返回 **`__instance.Spawned`**。
未部署的基站跳过本次 `Tick()`；重新安装后执行原方法。外层箱子、其他建筑和容器仍按原机制更新。

`AccessTools.TypeByName` 在启动时解析目标。要求目标为 `Building_Turret` 子类，且自行覆写
`Verse.Entity.Tick()`（无参、实例、非抽象、非泛型、返回 `void`）。CE 缺席时跳过；
缺少主类、签名漂移或安装失败时，日志中有 `[Weapon Station Minified Tick Fix]` 警告。
不会沿继承链给公共基类打补丁。发布 DLL 只引用 `System.Runtime`、`Assembly-CSharp` 和 `0Harmony`。

## 核验基线与退役

2026-12-17 核验，Weapon Station **1.4.3**（工坊 `3807251471`，两个 DLL 本地修改时间均为 2026-10-14）。

| 文件 | SHA-256 |
| --- | --- |
| `Assemblies/WeaponStation.dll` | `99FBD0994163BA72AD744B1EF7FFD99D2679BDE6489D2B82B8A268AD0F2C3924` |
| `CombatExtended/Assemblies/WeaponStation_CE.dll` | `C68D66AAA7D674B6251FC56297A16360C662DF70FB2FAEAD12A391E3A296D802` |
| `Assembly-CSharp.dll`（1.7.5041 rev1065） | `031463BB992F011DE23FA06302181735C4B80B3546C683D33ADA090D3BAE28AB` |
| `0Harmony.dll`（3.0.0.0） | `14F05294C3D35EA3E45B15E73DE5ADA2E5FFE61C6A867DCEFD07DADCEA517981` |
| `CombatExtended.dll`（可选验证） | `3A107A7857067C57D6D4100F28F9E8BF046C89F28D1443570322F8F6D1AA133E` |

上游版本、文件时间或 `Get-FileHash` 结果变化时，重新检查两个覆写和原版容器调度。
如果上游已在任何基站逻辑前对未部署状态早退，或原版已停止调度内层建筑，分别在普通版和
适用的 CE 版确认：无补丁时打包读档不报错、不耗电、待安装武器不访问空地图，重装后正常
运转，即可退役。只修电池空引用或只改一个版本时仍需复核另一条路径。签名变化导致跳过
只说明补丁没有挂上，不能据此认定上游已修好。

## 构建与离线验证

在本目录用 PowerShell 和 .NET 10 执行。发布工程可覆盖 `GameRoot`、`HarmonyPath`；
驱动可覆盖 `GameRoot`、`WorkshopRoot`。构建仅把发布 DLL 复制到 `1.7/Assemblies/`。

```powershell
$out = "$env:TEMP\opencode\weaponstation-minified-tick-fix\build"
dotnet build Source/WeaponStationMinifiedTickFix.csproj -c Release --artifacts-path $out -p:DebugType=None
dotnet build Validation/Driver/Driver.csproj -c Release --artifacts-path $out -p:DebugType=None
$driver = "$out\bin\Driver\release\Driver.dll"
$fix = "$PWD\1.7\Assemblies\WeaponStationMinifiedTickFix.dll"
dotnet $driver $fix
$steam = 'A:\SteamLibrary\steamapps'
dotnet $driver $fix "$steam\common\RimWorld\Mods\CombatExtendedLocal\Assemblies\CombatExtended.dll" "$steam\workshop\content\294100\3807251471\CombatExtended\Assemblies\WeaponStation_CE.dll"
```

两次运行分别通过 **9/9**（无 CE）、**16/16**（含 CE）。驱动用真实 DLL 创建地图索引有效的
`MinifiedThing`，从箱子 `DoTick()` 进入真实持有链。用未执行电池 `PostSpawnSetup` 的状态
模拟读档，不加载玩家存档。每次先复现电池 NRE、放电和待安装武器 NRE，再执行发布 DLL
的启动入口，核对实际挂钩集合。两种打包状态各走 30 tick，电量保持 100 Wd；取出后恢复
`Spawned` 并调用电池 `PostSpawnSetup`，首 tick 电量 99.999 Wd，与未打补丁基线一致。
上游修复后，驱动的 RED 断言预期会失败，应按上节核对具体原因。

安装只需 `About/About.xml`、`LoadFolders.xml` 和 `1.7/Assemblies/WeaponStationMinifiedTickFix.dll`。
游戏内浅测：载入已有打包基站的存档，解除暂停，观察上述异常是否还在持续出现。

## 给上游作者的反馈

> 你好！1.7.5041、武器基站 1.4.3 下，卸载后留在箱子里的基站在读档后仍会被
> `ThingOwner.DoTick()` 调度。内层电池没走 `PostSpawnSetup`，所以在 `CompTick` 读
> `_powerComp.PowerOn` 时会连续报空引用。普通版和 CE 版用真实 DLL 都能离线复现；
> 刚卸载时还会继续耗电。建议在两版基站 `Tick()` 最开头加 `if (!Spawned) return;`，
> 也能避免待装武器访问空的 `Map`。谢谢！
