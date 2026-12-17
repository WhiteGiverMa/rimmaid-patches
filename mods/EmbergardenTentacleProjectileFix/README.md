# 烬园触手炮弹索引修复（RimWorld 1.7）

独立 Harmony sidecar。修复 **Cinders of the Embergarden** 的触手炮弹在战斗中刷
`System.ArgumentOutOfRangeException: Index was out of range` 的问题。

- packageId：`whitegiver.embergarden.tentacleprojectilefix`
- 依赖：Harmony（`brrainz.harmony`）、Cinders of the Embergarden（`BreadMo.Cinders`，工坊 `3421959154`）
- loadAfter：`brrainz.harmony`、`BreadMo.Cinders`
- 零编译期依赖：只引用 `Assembly-CSharp.dll`、`UnityStubs.dll`、`0Harmony.dll`；
  `Embergarden.Projectile_Tentacle` 按名字解析、契约校验后再打补丁。
- 不修改工坊 DLL、不修改游戏目录、不要求存档迁移。禁用本补丁并重启即完全回退。

## 现象

Cinder 的战争机器/触手炮塔开火时，日志反复出现：

```
Exception ticking Cinder_TentacleGourdProjB<id> (at (<cell>)):
System.ArgumentOutOfRangeException: Index was out of range.
Must be non-negative and less than the size of the collection. (Parameter 'index')
   at System.Collections.Generic.List`1.get_Item(Int32 index)
   at Embergarden.Projectile_Tentacle.Tick()
   at Embergarden.Projectile_Tentacle.HitEffect()
```

开发模式下每发炮弹会刷多条；非开发模式下 `Log.ErrorOnce` 会按 thing 抑制重复，但炮弹仍然
可能卡在异常状态。异常发生在 `Tick` 的 `Impact` 之前，因此**命中的伤害/结算可能被跳过**，
不只是视觉问题。

## 根因（反编译证据）

`Embergarden.dll`（工坊 `3421959154`，1.7，2026-12-08 05:09，SHA-256
`05BE81EA179C84900A64038824F079992796507049D9EECC6F646A87E1426B68`）中的
`Embergarden.Projectile_Tentacle`：

| 位置                 | 代码                                                                              | 问题                                                               |
| -------------------- | --------------------------------------------------------------------------------- | ------------------------------------------------------------------ |
| `HitEffect()` 开头   | `if (index >= tentacles.Count) index = tentacles.Count - 1;`                      | 轨迹列表为空时把 `index` 变成 `-1`，随后 `tentacles[index]` 抛越界 |
| `Tick()` 动画段      | `index = flightTicks / Props.tickPerTentacle;` 后只检查 `index < tentacles.Count` | 没有 `index >= 0`；`flightTicks` 为负时 `index` 为负               |
| `Tick()` 动画段      | `tentacles[index - 1]`（`angle.HasValue && tentacleFleck != null` 时）            | `index == 0` 时读 `tentacles[-1]`，没有下界保护                    |
| `HitEffect()` 命中段 | `tentacles[Mathf.Min(index, tentacles.Count - 1)]`                                | `index == -1` 时 `Mathf.Min` 仍返回 `-1`                           |

`Cinder_TentacleGourdProjB` 的定义在
`1.7/Defs/ThingDefs_Misc/Weapon_Mounted.xml`，`thingClass` 为
`Embergarden.Projectile_Tentacle`，由 `Cinder_Mounted_Tentacle` 使用。问题出在模组自身的
轨迹索引运算，不是原版 `Bullet`、不是 CE（当前存档未启用 CE），也不是存档损坏。

## 修复

补丁**替换** `Projectile_Tentacle.Tick`（Prefix 返回 `false`），保留上游流程
（CompTick → lifetime/flight 动画 → landed → ticksToImpact → Impact），但：

1. `index` 计算后立即钳到 `>= 0`；
2. `tentacles[index - 1]` 只在 `index > 0` 时执行；
3. 轨迹列表为空时跳过动画/命中特效，不再把 `index` 变成 `-1`；
4. `HitEffect` 的 `index` 同时钳上下界；
5. 所有 `tentacles[...]` 访问前都保证 `0 <= index < Count`。

`Impact` 仍通过反射调用上游 `Projectile_Tentacle.Impact(Thing, bool)`，伤害、战斗日志与
原版逻辑一致。补丁不改变正常轨迹的视觉效果或伤害。

## 契约与失效

- `Apply()` / `Unapply()` 为 public static；`IsApplied` 可查询；离线驱动可直接调用。
- 启动时按名字解析 `Embergarden.Projectile_Tentacle` 与
  `Embergarden.ProjectileProperties_Tentacle`，并逐项校验 `Tick` / `Impact` 的签名、
  `tentacles` / `index` / `angle` / `EmissionColor` 字段、`Projectile` 的
  `lifetime` / `ticksToImpact` / `origin` / `destination` / `landed` 字段，以及
  `tickPerTentacle` / 各 Fleck/Effecter/Color 字段。任何一项缺失或改型 → 不装补丁并
  `Log.Warning`，原方法保持原样。
- 不使用 `Harmony.PatchAll()`；`Apply()` 外层 try/catch，启动不会因本补丁崩溃。
- 启动时对 `Embergarden.dll` 做 SHA-256 哨兵；上游更新后日志会出现
  `Embergarden.dll changed since the audited build`，此时应重新核对 `Tick`/`HitEffect`
  再决定是否保留。由于本补丁**替换**了 `Tick`，上游如果自行修复了索引问题，建议直接
  禁用本补丁（无需回退存档）。
- 上游把 `Tick` / `HitEffect` 改名或改签名、或把 `tentacles` 改成别的容器：
  `Apply` 的契约校验会失败并打印 `sidecar is inactive`，此时按新签名重做。

## 离线验证（真实 DLL）

`Validation/Driver` 加载真实 `Assembly-CSharp.dll`、`UnityStubs.dll`、`0Harmony.dll`、
`Embergarden.dll` 与构建出的 `1.7/Assemblies/EmbergardenTentacleProjectileFix.dll`，
在同一进程内先跑 RED（未打补丁基线）再 `Apply()` 跑 GREEN。共 7 项断言，全部通过：

```
dotnet build Source/EmbergardenTentacleProjectileFix.csproj -c Release
dotnet build Validation/Driver/Driver.csproj -c Release
dotnet Validation/Driver/bin/Release/net10.0/Driver.dll
```

RED（上游确实有问题）：

- 空轨迹调用 `HitEffect()` → `ArgumentOutOfRangeException`。
- `flightTicks = -2`（`lifetime = 23`、`STI = 20`、`tickPerTentacle = 2`）时调用
  `Tick()` → `tentacles[index - 1]` 抛 `ArgumentOutOfRangeException`。

GREEN（补丁后）：

- 空轨迹 `HitEffect()` 直接返回，不再抛异常。
- `index = -1` 的 `HitEffect()` 钳到 `0`。
- `index = -1` 的 `Tick()` 钳到 `0`，`ticksToImpact` 仍正常递减。
- 正常炮弹连续 5 tick 的 `lifetime` / `ticksToImpact` / `index` / `angle` / 轨迹数量与
  未打补丁基线逐项一致。
- `Unapply()` 后原方法恢复并重新抛出 RED 异常；再次 `Apply()` 可重装。

## 上游基线

| 文件                                              | 日期             | SHA-256                                                            |
| ------------------------------------------------- | ---------------- | ------------------------------------------------------------------ |
| `3421959154/1.7/Assemblies/Embergarden.dll`       | 2026-12-08 05:09 | `05BE81EA179C84900A64038824F079992796507049D9EECC6F646A87E1426B68` |
| `Assembly-CSharp.dll`（RimWorld 1.7.5028 rev893） | —                | `2C7329071431F108378CC1D2C2B0D2A3DCEBD5D3053D7BD4F60684FD00966919` |

构建产物：`1.7/Assemblies/EmbergardenTentacleProjectileFix.dll`，
SHA-256 `38BC506D03EECBDB825A7B33BAD1A8C0AB02CFB6C2C5A979808237C2989E2869`。
程序集引用只有 `Assembly-CSharp`、`UnityStubs`、`0Harmony` 与 `System.*`，没有
`Embergarden`。

## 构建、部署、退役

```
dotnet build Source/EmbergardenTentacleProjectileFix.csproj -c Release
```

可覆盖 `GameRoot`、`HarmonyPath`。安装包只需 `About`、`LoadFolders.xml`、
`1.7/Assemblies`。部署到游戏 `Mods/` 后需在 Mod 列表中启用并重启一次；禁用即回退。

**退役信号**

- 上游自己给 `index` 加了下界/空轨迹保护，或把 `tentacles[index - 1]` 改成
  `Mathf.Max(0, index - 1)`：禁用本补丁。
- 上游把 `Tick` 重构（不再 override、改名、改签名）：契约校验失败，按新方法重做。
- 上游 `Embergarden.dll` 哈希变化：按日志哨兵提示重新核对，不盲目沿用。
- 启用后仍看到来自 `Embergarden.Projectile_Tentacle` 的 `ArgumentOutOfRangeException`：
  说明还有未覆盖的列表访问，按新日志与反编译结果补契约/补丁。

## 给作者的反馈草稿

> 1.7（2026-12-08 的 `Embergarden.dll`）下，`Cinder_TentacleGourdProjB` 每次开火会在
> `Projectile_Tentacle.Tick()` / `HitEffect()` 抛
> `ArgumentOutOfRangeException: Index was out of range`。
>
> 反编译看到两处没有下界保护：
>
> 1. `HitEffect()` 开头 `if (index >= tentacles.Count) index = tentacles.Count - 1;`，
>    空轨迹时 `index` 变成 `-1`，随后 `tentacles[index]` 越界；
> 2. `Tick()` 里 `index = flightTicks / tickPerTentacle` 只判断 `index < tentacles.Count`，
>    且 `tentacles[index - 1]` 在 `index == 0` 时没有保护。
>
> 异常发生在 `Impact` 之前，炮弹可能重复报错或丢失命中结算。建议把 `index` 钳到
> `[0, tentacles.Count - 1]`，空轨迹直接跳过特效；`tentacles[index - 1]` 改成
> `tentacles[Mathf.Max(0, index - 1)]` 或加 `index > 0` 条件。复现栈：
>
> ```
> at System.Collections.Generic.List`1.get_Item(Int32 index)
> at Embergarden.Projectile_Tentacle.Tick()
> at Embergarden.Projectile_Tentacle.HitEffect()
> ```
