# RimIOT 兼容与搬运修复 / RimIOT Compat Fix

`whitegiver.rimiot.compatfix` · 版本 / version `1.0.0` · 作者 / author `WhiteGiverMa`

面向 RimWorld **1.7** 的独立 Harmony sidecar。仅针对已审计的 `CN.RimIOT`（Workshop `3723972815`）基线在运行时撤除/收窄问题补丁；不包含或再分发 RimIOT 源码、DLL、Def 或材质，不修改工坊文件、存档、`ModsConfig.xml`。

An independent runtime-only Harmony sidecar for the audited RimIOT baseline. It restores vanilla storage/drop/pickup semantics at broken seams, keeps narrowly guarded terminal transfers, and adds immediate storage synchronization. It never edits the Workshop mod.

## 依赖与顺序 / Dependencies and load order

- 必需 / required: `brrainz.harmony`, `CN.RimIOT`
- `loadAfter`: `brrainz.harmony` → `CN.RimIOT` → `adaptive.storage.framework` → `mehni.pickupandhaul` → `puremj.mjrimmods.storagerefillhysteresis`
- 编译目标 / build: `.NET 10`, `Nullable=enable`, `TreatWarningsAsErrors=true`
- 产物 / assembly: `Assemblies/RimIOTCompatFix.dll`
- RimIOT/ASF 仅通过反射与缓存的 `DynamicMethod` 委托访问；本项目没有 RimIOT 或 ASF 编译期程序集引用。

## 修复范围 / Fix matrix

| 子系统       | 已核验的 RimIOT 目标                                                                                          | 处理方式                                                                                                                                                                                                                                                                                                                                                              |
| ------------ | ------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 仓储搜索     | `Patch_StoreUtility_TryFindBest` 的 Prefix/Postfix；`Patch_StoreUtility_TryFindBestCellFor` 的 Prefix/Postfix | 对两个 `StoreUtility` 原方法执行四次**精确方法级** unpatch。恢复 vanilla + ASF + StorageRefillHysteresis 搜索，不再让 `summary.isFull` 隐藏满格但半满的堆叠。绝不对 `CN.RimIOT` 使用 `UnpatchAll`。                                                                                                                                                                   |
| 终端存放     | `Patch_TryDropCarriedThing_Deposit_NoCount.Prefix`、`..._Count.Prefix`                                        | 精确撤除两个 Prefix；在两个 `TryDropCarriedThing` 重载上安装细守卫。只处理带接口标记、`Direct`、`dropLoc == targetB.Cell` 的存放，排除 `DoBill`、染色、原子燃料/炮台、`ToCellNonStorage` 和 `JobDriver_HaulToContainer`。验证供电、相邻、同网络、目标启用、原版存储有效、无静态火、未禁用后，交还 vanilla 完整参数与 `placedAction`。失败或部分放置不把余量丢到脚下。 |
| 远程取料     | `Patch_TryStartCarry.Prefix`、`Patch_TryStartCarry_NetworkGeneric.Prefix`                                     | 精确撤除两个 Prefix；仅在原两种网络取料场景安装守卫。先拒绝不兼容已持堆叠、不可接收容器、无效数量，再交还 vanilla `TryStartCarry`，保留 split/add、`reserve`、选择及资源更新。取料时清除 HaulToCell 的接口 `targetC`，避免网络外目的地被重定向回终端。                                                                                                                |
| 搬运重定向   | `Patch_StartPath_NetworkItemRedirect.TryRedirectCarryToInterface`                                             | 仅允许 `HaulToCell + ToCellStorage`（含 merge workgiver）与 PUAH `UnloadYourHauledInventory`（`HaulMode.Undefined`）。不覆盖任何已有 `targetC`；要求 `dest.Cell == targetB.Cell` 且 B 为有效格子而非 Thing。保护 `DoBill` 等任务。                                                                                                                                    |
| 货架同步     | `MapComponent_NetworkManager.OnItemAdded`、`ThingGrid.RegisterInCell` / `DeregisterInCell`                    | 用干净 Prefix 替代 `OnItemAdded`，保留 `AddToIndex`、`OnContainerItemDelta` 与 rebalance predicate，删除无效的 `StoreUtility.IsInValidBestStorage` 搜索。为 RimIOT 原补丁排除的 `Building_Storage`（含 ASF 风格子类）补上实时注册/注销同步。                                                                                                                          |
| 仓储组       | `StorageSettings.Priority` setter                                                                             | `StorageGroup` 优先级变化时按网络引用去重，每个受影响网络仅调用一次 `OnStorageSettingsChanged`，更新 `MaxPriority`、摘要与 rebalance。                                                                                                                                                                                                                                |
| 区域变化     | `Zone_Stockpile.AddCell` / `RemoveCell`                                                                       | 普通格子刷新 `ContainerSummary` 并将 item index 标脏；格子含 `InputConnector` 时调用 `NotifyTopologyChanged`，覆盖扩展和移除连接器的两条路径。                                                                                                                                                                                                                        |
| 后台搬运保护 | `StorageNetwork.DequeueForRebalance`                                                                          | 若出队物品已被玩家阵营预留，返回 `null`，避免 `TickRebalance` 传送正在搬运/制作/使用的物品；未预留物品行为不变。                                                                                                                                                                                                                                                      |

共执行 **8 个精确 upstream unpatch**，在 **11 个目标方法**上安装 sidecar 守卫。

## 上游哈希哨兵 / Upstream sentinel

| 文件                                            | 审计 SHA-256                                                       |
| ----------------------------------------------- | ------------------------------------------------------------------ |
| RimWorld `Assembly-CSharp.dll` 1.7.5021 rev1365 | `2cb3c7a43d312f988864d2e8fc17a4e998764bf5fabc67d4c30c8a894c0d9cd9` |
| `UnityStubs.dll`                                | `773e05ef86d20b1c34ab11489fd16a73cc7c188be32fe9dbb1e03cf2fcd52d3a` |
| Harmony 1.7 `0Harmony.dll`                      | `7252fbe77bc96fcfb5e6aa446a4957f4547de312d889046fe3ec7d15f7f0fcf5` |
| RimIOT 1.6 `RimIOT.dll`                         | `6194d744f0d89f08d777134160422cbf6e4332bd45361b6bcc3c6c7521d3ffe6` |
| `RimIOT.Compat.ASF.dll`                         | `74c052ec2823aaa517b170691610b639b0a70614907a6c7585b19490a3a498eb` |
| `AdaptiveStorageFramework.dll`                  | `28daa37ade4144cad2b7669edfda2201f9c0e8e99d4639853131e066026935b9` |

核心 DLL 哈希不匹配时记录 Warning 并**完全停用**：不 unpatch、不安装任何 sidecar 补丁。全部目标方法、委托和已安装的 upstream patch 在任何 Harmony 变更前预检；签名或安装关系漂移时拒绝应用。ASF compat 哈希只作信息警告，因为本 sidecar 不修改该程序集。

上游更新后应重新审计。若上游已恢复原版搜索/安全存放与取料、收窄重定向，并补齐货架/仓储组/区域及预留物品同步，应停用并移除此 sidecar，而不是叠加两套修复。

## 明确未覆盖 / Trade-offs and untouched scope

- 首次发布刻意不改 `Patch_IsValidStorageFor`、`Patch_ErrorCheckForCarry`、`TryFindBetterCell` 或其余 `isFull` 消费者。
- 不重写 `TickRebalance` 的跨容器半堆合并/后台 `isFull` 引擎；恢复 vanilla 搜索后可能出现原版同网络 merge job，这是有意的正确性优先取舍。
- 放弃 RimIOT 的全网络溢出放置优化；不补记其可选 transfer statistics。
- 不是对所有 RimIOT、ASF、OgreStack、PUAH 组合的线上认证。离线测试覆盖 70/100 部分放置、750 堆叠上限搜索、PUAH job/库存语义和 `Building_Storage` 子类；YaOpt 并行 WorkGiver 组合未测。
- 未做真人游戏内表面验证，也未部署到游戏 `Mods/`。

## 构建与真实 DLL 离线验证 / Build and validation

```pwsh
dotnet build G:\dev\rimmaid-patches\mods\RimIOTCompatFix\Source\RimIOTCompatFix.csproj -c Release --nologo
pwsh -NoProfile -File G:\dev\rimmaid-patches\mods\RimIOTCompatFix\Validation\validate.ps1 `
  -QaDirectory 'C:\Users\A1337\AppData\Local\Temp\opencode\rimiot_compat_qa'
```

`validate.ps1` 依次构建 Release、构建验证驱动并运行独立 `bind → red → green` 进程：

1. `bind` 先核验上表六个原始 DLL 哈希，再只在 QA 目录写 Cecil 隔离副本。Core 仅清空配置/美术初始化 cctor；RimIOT/ASF 副本仅将 UnityEngine AssemblyRef 重定向到 `UnityStubs`，不改其行为方法体。绝不写入游戏或工坊目录。
2. **RED：18/18 assertions**。真实 RimIOT patch 保持活动；复现满摘要候选跳过、失败存放脚下吐料、回调/余量问题、不兼容取料 split 丢失、忽略 reserve 与 Dead/Down、DoBill `targetC` 被覆盖；另验证哈希不匹配时 0 sidecar mutation 且 upstream patch 完整。
3. **GREEN：63/63 assertions**。验证 8 个精确 unpatch、11 个安装目标及第三方存储 Postfix 保留；覆盖完整/部分存放、六种无效目标、非存放直通、PUAH、普通/通用/异常取料、重定向白名单、货架及子类实时同步、组优先级去重、区域/连接器和预留物品保护。

最近一次上述命令结果：两个构建均 **0 warnings / 0 errors**，`bind + RED + GREEN` 全部通过（合计 **81 项行为断言**）。输入哈希收据写入 QA 目录的 `receipts/validation-inputs.sha256.json`；`Assemblies/RimIOTCompatFix.dll` 与 Release 构建输出 SHA-256 一致。
