# 2026-12-10 触手炮弹 ArgumentOutOfRangeException

## 现场

- 游戏：RimWorld 1.7.5028 rev893（Waylith）。
- 上游：Cinders of the Embergarden，工坊 `3421959154`，
  `1.7/Assemblies/Embergarden.dll` 2026-12-08 05:09，
  SHA-256 `05BE81EA179C84900A64038824F079992796507049D9EECC6F646A87E1426B68`。
- 战斗日志（开发模式）：

```
Exception ticking Cinder_TentacleGourdProjB<id> (at (<cell>)):
System.ArgumentOutOfRangeException: Index was out of range.
Must be non-negative and less than the size of the collection. (Parameter 'index')
   at System.Collections.Generic.List`1.get_Item(Int32 index)
   at Embergarden.Projectile_Tentacle.Tick()
   at Verse.Thing.DoTick()
```

同一发炮弹还会出现：

```
   at System.Collections.Generic.List`1.get_Item(Int32 index)
   at Embergarden.Projectile_Tentacle.HitEffect()
   at Embergarden.Projectile_Tentacle.Tick()
```

非开发模式下 `Log.ErrorOnce` 按 thing 抑制重复，所以每发只看到一条
`Suppressing further errors`。

## 上游代码

`Projectile_Tentacle.Tick`（反编译）：

```csharp
base.lifetime--;
if (flightTicks % Props.tickPerTentacle == 0)
{
    ...
    index = flightTicks / Props.tickPerTentacle;
    if (index < tentacles.Count)          // 没有 index >= 0
    {
        if (angle.HasValue && Props.tentacleFleck != null)
        {
            ... tentacles[index - 1] ...  // index == 0 时越界
        }
        ...
        ... tentacles[index] ...          // 负 index 时越界
    }
}
```

`Projectile_Tentacle.HitEffect`：

```csharp
if (index >= tentacles.Count)
{
    index = tentacles.Count - 1;          // 空列表 -> -1
}
if (angle.HasValue && Props.tentacleHitFleck != null)
{
    ... tentacles[Mathf.Min(index, tentacles.Count - 1)] ...
}
if (Props.hitEffecterDef != null)
{
    ... tentacles[index] ...              // -1 时越界
}
```

`Cinder_TentacleGourdProjB`（`1.7/Defs/ThingDefs_Misc/Weapon_Mounted.xml`）的
`thingClass` 是 `Embergarden.Projectile_Tentacle`，由 `Cinder_Mounted_Tentacle`
（战争机器的触手炮塔）使用。`tickPerTentacle = 2`，`speed = 65`。

## 失败链

1. 炮弹在飞行/命中时 `flightTicks` 或 `index` 出现负值，或者轨迹列表为空；
2. `Tick` 先读 `tentacles[index - 1]`，或 `HitEffect` 把 `index` 钳成 `-1`；
3. `List.get_Item` 抛 `ArgumentOutOfRangeException`；
4. 异常在 `Tick` 的 `Impact` 调用之前中断，命中结算可能被跳过；开发模式每 tick 重复打印，
   非开发模式按 thing 抑制。

现有证据能确定异常来自上述列表访问之一（`Tick` 的 `tentacles[index - 1]` /
`tentacles[index]`，或 `HitEffect` 的 `tentacles[...]`），但未能从运行中实例取到
`tentacles.Count` / `index` / `flightTicks` 的精确快照；补丁因此覆盖**所有**列表访问的
下界与空列表情况，而不是只修一个分支。

## 补丁

`EmbergardenTentacleProjectileFix` 1.0.0：

- Prefix 替换 `Projectile_Tentacle.Tick`，保留上游流程；
- `index` 钳到 `>= 0`；`tentacles[index - 1]` 仅在 `index > 0` 时执行；
- 空轨迹跳过动画/命中特效，不再产生 `-1`；
- `HitEffect` 同时钳上下界；
- `Impact` 仍调用上游 `Projectile_Tentacle.Impact`。

## 验证

真实 DLL 离线驱动（RED 2 + GREEN 5）：

```
dotnet Validation/Driver/bin/Release/net10.0/Driver.dll
```

- RED 空轨迹 `HitEffect` 抛 `ArgumentOutOfRangeException`；
- RED `flightTicks = -2` 的 `Tick` 抛 `ArgumentOutOfRangeException`；
- GREEN 空轨迹/负索引均不再抛，正常 5 tick 的
  `lifetime` / `ticksToImpact` / `index` / `angle` / 轨迹数量与上游基线一致；
- `Unapply()` 后 RED 恢复，`Apply()` 可重装。

## 游戏内验证步骤

1. 在 Mod 列表启用 `烬园触手炮弹索引修复`，重启游戏；
2. 读档后找 Cinder 战争机器/触手炮塔开火（或开发者模式生成一只）；
3. 看 `Player.log`：不应再出现
   `Exception ticking Cinder_TentacleGourdProjB... ArgumentOutOfRangeException`；
4. 炮弹应正常命中/结算，触手弹道视觉不变。

## 退役

上游自行加上索引下界/空轨迹保护后禁用本补丁即可。上游 `Embergarden.dll` 哈希变化时，
日志会打印哨兵警告；先核对 `Tick` / `HitEffect` 再决定是否保留。
