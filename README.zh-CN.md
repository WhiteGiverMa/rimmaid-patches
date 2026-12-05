# Rimmaid Patches（中文说明）

**中文** | [English](README.md)

由 WhiteGiverMa 维护的一组小型、可独立加载的 RimWorld 补丁 mod。

这是一个源码与恢复用的 monorepo。`mods/` 下的每个目录都保留自己的 `About.xml`、package ID、依赖、加载顺序和部署生命周期。

## 安装方式（重要）

- 每个 mod 都是独立目录。安装时**只把单个 mod 目录复制到游戏的 `Mods/` 文件夹**，例如 `Mods/CEOverpenetration`。
- 不要把整个 monorepo 根目录复制进 `Mods/`，也不要不加区分地安装全部目录。
- `archive/` 是已退役的实验，`tools/` 是诊断工具，`upstream-patches/` 是给第三方项目用的补丁记录，这三类都不应安装进游戏。
- 本次迁移不修改正在运行的游戏、配置或已安装的 mod。独立补丁放在 `mods/`；无法独立安装的第三方项目内改动另存为恢复片段。

## 仓库政策

- `mods/` 只包含本地编写或维护的补丁。
- 上游项目和完整的第三方 mod 镜像保留在它们自己的仓库中，不收录在这里。
- 保留既有的 package ID，已安装游戏的 mod 列表可以继续正常工作。
- 当发布用程序集属于 mod 可部署包的一部分时，允许随 mod 一起提交；临时的 `bin/` 和 `obj/` 输出不提交。
- 存档、日志、本地配置、包含个人游玩状态的诊断信息、agent 工作文件一律不发布。
- 每个补丁都应记录：依赖项、失败链路、验证状态，以及上游更新后的退役信号。

这是一次快照迁移。更早的历史保留在 [MIGRATION.md](MIGRATION.zh-CN.md) 列出的原始仓库中，这些仓库只在新快照发布并验证之后才会归档。五个由 Git 管理的导入记录了精确的源提交；原本没有版本管理的补丁则通过来源描述和保留二进制的哈希来标识。

## 补丁列表

机器可读的元数据见 [`manifest.json`](manifest.json)。

「Active（活跃）」描述的是导入时的本地配置状态，不代表与当前所有上游版本兼容。本次迁移没有用游戏会话做验证。Fortified 缩小（minify）实验被保留下来作为历史记录，但已知它并没有实现声称的防护，**不推荐安装**。

| 目录 | 用途 | 导入时状态 |
|---|---|---|
| `CEOverpenetration` | CE 弹道过穿 | 活跃，游戏内 QA 待做 |
| `CEEliteCombatTweaks` | CE 精英殖民地瞄准与冷却调整 | 活跃，游戏内 QA 待做 |
| `CEBreachingFix` | CE 破墙 AI 与射击位置防护 | 活跃，游戏内 QA 待做 |
| `DMS_Synthetic_Apparel_Repair` | DMS 护甲与武器修复 | 活跃，游戏内 QA 待做 |
| `Fix_ExosuitDummyMeat` | 防止 Exosuit 假人肉类 def 重复 | 活跃 |
| `BossgroupConcurrentSummons` | 可选的 bossgroup 并发召唤 | 活跃，游戏内 QA 待做 |
| `DMSWorkTypeCacheFix` | 派系变更后使机械体工作类型缓存失效 | 活跃，游戏内 QA 待做 |
| `KeyzAllowUtilitiesFinishOffFix` | 防护已消失目标的 Finish Off | 活跃，游戏内 QA 待做 |
| `WVC_CE_CompatPatch` | 限制不兼容的大范围 GenRadial 搜索 | 活跃的旧版 sidecar；含重建源码 |
| `DubsPerformanceAnalyzerFix` | 防护 DPA 中格式异常的 Tick Things 条目（[中文说明](mods/DubsPerformanceAnalyzerFix/README.zh-CN.md)） | 活跃，游戏内 QA 待做 |
| `BugFix_CE_BodyShapeFallback` | CE 体型与格挡边缘情况修复 | 活跃 |
| `BugFix_FortifiedCE_MinifyNullGuard` | Fortified 空引用防护的历史尝试（[中文说明](mods/BugFix_FortifiedCE_MinifyNullGuard/README.zh-CN.md)） | 已知无效；不要安装 |
| `CE_Fix_IsHunkering_NRE` | CE 压制与治疗防护 | 活跃，游戏内 QA 待做 |
| `CE_Fix_MiliraFloatUnitElevation` | Milira 浮空单位的碰撞高度与目标策略 | 活跃，游戏内 QA 待做 |
| `Fix_CeleTech_DuplicateEquippableComps` | 移除重复的 verb owner，同时保留卸装行为 | 活跃，游戏内 QA 待做 |
| `Fix_DMS_BookGrammarAndHeavyShield` | DMS 书本语法与重盾身体部位 XML 修复 | 活跃 |
| `Fix_WRMegaCorp_QuestExposeData` | 移除任务数据的重复深度序列化 | 活跃，游戏内 QA 待做 |
| `LocalFix_MiliraFlightNullCheck` | 防护没有飞行组件的 Milira 飞行追踪器 | 活跃，游戏内 QA 待做 |
| `WolfeinWeaponBoxCE` | [沃芬超容武器箱 CE 容量滑条](mods/WolfeinWeaponBoxCE/README.md)，默认体积 +350、重量 +0 | 2026-09-20 新增，游戏内 QA 待做 |
| `WeaponStationCERecoilFix` | [武器基站 CE 特殊武器后坐力兼容](mods/WeaponStationCERecoilFix/README.md)，不改特殊攻击，保留标准 CE 动画 | 2026-10-20 新增，用户确认游戏内验证正常 |
| `CeleTechManagedWorkTableFix` | [天工铸造自动化中枢修复](mods/CeleTechManagedWorkTableFix/README.md)，材料枚举快照 + 需材质产物补默认主导材料 | 2026-10-20 新增，2026-10-27 更新至 1.1.0，用户确认游戏内验证正常 |
| `AutoAbilityNullTargetFix` | [自动技能空目标检查修复](mods/AutoAbilityNullTargetFix/README.md)，范围技能友军检查对无 Pawn 目标空安全 | 2026-10-27 新增，本地 sidecar 补丁，用户确认游戏内验证正常 |
| `CicadaVolumeControl` | [蝉鸣/环境虫鸣独立音量](mods/CicadaVolumeControl/README.md)，Mod 设置实时 0–100% 滑条，无需 Harmony | 2026-10-23 新增，游戏内 QA 待做 |
| `SunlightFuelGeneratorFacility` | [日光燃料发电设施](mods/SunlightFuelGeneratorFacility/README.md)，城塞贴图/占地 + 米莉拉日光燃料，发电量/容量/日耗可调，含排出燃料 gizmo 并为城塞燃油设施补同款按钮 | 2026-10-25 新增，用户确认游戏内验证正常 |
| `ReinforcedConcreteHeavyBridge` | [钢筋混凝土重型桥梁](mods/ReinforcedConcreteHeavyBridge/README.md)，默认14钢筋混凝土/格，造价可调、自动补桥可选钢铁或钢筋混凝土，含卸载前转换与程序化工坊封面 | 2026-10-25 新增，游戏内 QA 待做 |
| `ReplaceStuffBridgeReplacement` | [桥梁原位替换](mods/ReplaceStuffBridgeReplacement/README.md)，木桥上直接放原版或钢筋混凝土重型桥梁蓝图，完工后按原版比例返还旧桥材料 | 2026-10-25 新增，游戏内 QA 待做 |
| `MilianWeaponInteractions` | [米莉安地面装备交互](mods/MilianWeaponInteractions/README.md)，武器格左键地图选取、右键原列表，单选机体右键地面武器／兼容衣物自行装备 | 1.1.0，2026-11-11，100 项真实 DLL 检查通过，用户确认衣物游戏内验证通过 |
| `DefaultsWorkPrioritiesLifeStageFix` | [Defaults 自定义儿童阶段兼容](mods/DefaultsWorkPrioritiesLifeStageFix/README.md)，修复工作优先级与生日策略对原版 HumanlikeChild 的硬编码 | 2026-10-26 新增，本地 sidecar 补丁，游戏内 QA 待做 |
| `WeaponStationFireModes` | [武器基站射击模式与装备属性](mods/WeaponStationFireModes/README.md)，仅无人基站接通 VFM 四种模式、自动选择、每武器配置及装备属性偏移，保留有人支架的操作员逻辑；1.1.0 按施法者类型与活动连发计数短路全局逐帧补丁并缓存基站组件 | 2026-10-27 新增，2026-11-14 更新至 1.1.0，本地 sidecar 补丁；1.0.0 用户确认游戏内验证正常，1.1.0 游戏内 QA 待做 |
| `MiliraDailyExpendRecipeFix` | [米莉拉日常扩展配方营养值修正](mods/MiliraDailyExpendRecipeFix/README.md)，20 个烹饪配方改用营养值、酱油/果酱按原料成本定价、修批量比例与三个暴利配方，纯 XML | 2026-10-27 新增，本地 sidecar 补丁，用户确认游戏内验证正常 |
| `DMSMechStorage` | [失能机关机兵封存](mods/DMSMechStorage/README.md)，机械师右键全系列 DMS 机兵（含 Cinders 墓碑）封存为 FFF 休眠建筑，复用原生封存/释放，征召待命可用，脚边画武器，保留自主/指挥语义与搬运姓名 | 2026-10-28 新增，v1.1.4，用户确认游戏内验证正常 |
| `StartCarryReentrancyFix` | [搬运取料重入修复](mods/StartCarryReentrancyFix/README.md)，取料失败结束或任务替换后立即停止旧回调，避免池对象复用污染新任务，保留完整/部分搬运 | 2026-10-30 新增，真实回调红绿验证通过，游戏内浅测待确认 |
| `DMSFloggerWeaponTags` | [古代军团鞭笞者装备修复](mods/DMSFloggerWeaponTags/README.md)，仅给该武器追加 Heavy 与 V_Gatling30mm，保留原标签和 2.5 数值 | 2026-11-02 新增，纯 XML sidecar，用户确认游戏内验证通过 |
| `DMSArcSprayFireMode` | [DMS 直射/扫射切换](mods/DMSArcSprayFireMode/README.md)，玩家逐枪切换原版命中/FFF 扫射；敌人永远扫射，CE 不生效；1.0.1 修复 More weapon sounds 重复继承目标覆盖入口 | 2026-11-10，1041 项无音效 / 1083 项组合验证通过，游戏内浅测待确认 |
| `PUAHStaleEntryFix` | [BulkLoad PUAH 残留清理](mods/PUAHStaleEntryFix/README.md)，在 Bulk Load 的 SoftlockCleaner 检查前移除既不在背包、也不在手中的 PUAH 幽灵记录，避免同一条掉落日志反复打印；上游方法改名时打印警告并跳过 | 2026-10-30 新增，本地 sidecar，附排查记录，游戏内日志观察待确认 |
| `Fix_WRMegaCorp_QuestRewardMultiplier` | [WRMegaCorp 任务奖励倍率初始化](mods/Fix_WRMegaCorp_QuestRewardMultiplier/README.md)，给三个 WRMegaCorp 任务脚本补上缺失的 `questRewardMultiplier` 变量，奖励不再算成 0；上游改名时 `PatchOperationConditional` 安静跳过；纯 XML | 2026-11-09 新增，XML 语法与 XPath 命中离线通过，游戏内待测 |
| `WhileYouAreNearbyMaintained` | [就近工作本地 1.7 维护分支](mods/WhileYouAreNearbyMaintained/README.md)，格子先距离过滤、补工作来源、安全归还弃用 Job；沿用原 ID 的本地替代，无额外线程；forked，许可未定 | 2026-11-09 新增，离线验证通过，游戏浅测待确认；作者要求即删除 |
| `PUAHDuplicateCompFix` | [PUAH 重复 Comp 修复](mods/PUAHDuplicateCompFix/README.md)，启动时按 compClass 去掉继承合并产生的重复 `CompHauledToInventory`，保留第一个，不碰其他 comp | 2026-11-02 新增，本地 sidecar 补丁，离线红绿通过，游戏内读档浅测待确认 |
| `NewRatkinDrawScaleCacheFix` | [鼠族缩放缓存线程安全修复](mods/NewRatkinDrawScaleCacheFix/README.md)，给 NewRatkinPlus 的 `GeneDrawScaleCache.Get` 与 `Recalculate(Pawn, out float)` 加同一把互斥锁，避免 1.7 并行预绘制下普通 `Dictionary` 被并发写坏；附给上游作者的说明 | 2026-11-07 新增，本地 sidecar，真实 DLL 16 线程红绿通过；重启后补丁注册成功，三次最小化恢复无 job fault，浅测观察通过（仍属概率性验证） |
| `UFLIDropProductAtFeet` | [联合轻工打印机脚底输出](mods/UFLIDropProductAtFeet/README.md)，通过持久化 Mod 设置与打印机底部开关，让全息打印机产物直接落在 InteractionCell 附近而非优先瞬移进远程储存；关闭后恢复 UFLI 原版投递 | 2026-11-09 新增，本地 sidecar，真实 DLL 红绿通过，用户确认游戏内验证通过 |
| `ITabGenesWidthFix` | [基因标签页宽度修复](mods/ITabGenesWidthFix/README.md)，修复 1.7 原版 `ITab_Genes` 单例在 def 解析时 `UI.screenWidth=0` 导致宽度永久为 0，打开基因标签页时 `met==0` 触发 `GenText.Truncate` 的 `Substring(0,-1)` 红字 | 2026-11-09 新增，本地 sidecar，真实 Assembly-CSharp 离线 RED/GREEN 通过，游戏内浅测待确认 |
| `PocketSandEquipReservationFix` | [Pocket Sand 地面装备预留修复](mods/PocketSandEquipReservationFix/README.md)，走向武器前补原版预约，保留背包切枪、重量检查和换装延迟 | 2026-11-10 新增，独立 sidecar，用户确认读档成功；地面装备玩法浅测待确认 |
| `EquippableAbilityPsycastLoadFix` | [装备Psycast读档修复](mods/EquippableAbilityPsycastLoadFix/README.md)，补能力构造参数；1.0.1移除旧版反射虚基类调用导致的读档递归 | 2026-11-10，真实读档入口与Scribe往返35项通过，用户确认读档成功；能力玩法浅测待确认，禁止使用1.0.0 |
| `UFLIIwbClipboardFix` | [联合轻工 BWM 订单剪贴板修复](mods/UFLIIwbClipboardFix/README.md)，修正字段读取与泛型列表转换，恢复 BWM → 打印机订单转贴；保留来源优先级、验证与克隆 | 2026-11-11 新增，真实 DLL 12红/36绿/2缺依赖检查通过，原生游戏 UI 浅测待确认；附上游反馈稿 |
| `FFFMechModificationQueueFix` | [FFF 机械体改装排程修复](mods/FFFMechModificationQueueFix/README.md)，防止同种改件排程被 `JobIsSameAs` 吞掉，改为单件预留并按任务独立计算可用余量（含 DMSSR 合成义体兼容） | 2026-11-12 新增，真实 DLL 33 项 RED/GREEN 检查通过，用户确认游戏内验证通过 |
| `WolfeinRestoreWorkPrioritiesFix` | [沃芬工作优先级初始化修复](mods/WolfeinRestoreWorkPrioritiesFix/README.md)，在非玩家沃芬袭击者生成期 `Pawn_WorkSettings` 尚未初始化时跳过外骨骼 `HediffComp_RestoreWorkPriorities` 的优先级保存/恢复，消除 `did not have work settings initialized` 红字与提前初始化副作用 | 2026-11-10 新增，真实 DLL 13 项 RED/GREEN 检查通过，启动注册与多日游戏内验证确认正常 |
| `CeleTechTurretUpgradePerfFix` | [天工铸造炮塔升级扫描优化](mods/CeleTechTurretUpgradePerfFix/README.md)，按地图索引排队升级的炮塔，无排队时 O(1) 跳过，有排队时只把相关炮塔交给原版验证器 | 2026-11-13 新增，真实 DLL 9 项 RED / 46 项 GREEN 检查通过，用户确认游戏内验证通过 |
| `HARAnimatePerfFix` | [HAR 动画缓存与并行渲染性能修复](mods/HARAnimatePerfFix/README.md)，以 `IEquatable` `ConcurrentDictionary` 与逐节点锁消除每次查询 98B 装箱、64B 字符串拼接及 1.7 并行预绘制下的 24B 结构体撕裂读 | 2026-11-13 新增，真实 DLL 21 项 RED / 51 项 GREEN 检查通过，用户确认游戏内验证通过 |
| `DMSEWorldPerfFix` | [DMSE 世界防空性能修复](mods/DMSEWorldPerfFix/README.md)，让 `StageOf`/`RadarWarm` 保持只读、自动休眠和平基线据点、缓存阵营导弹教义并索引活动 BVR 扫描节点 | 2026-11-28 升至 1.1.0 适配 `Fortified.*` 迁移，1,300 据点真实世界夹具 12 项 RED / 40 项 GREEN 检查通过；1.0.0 游戏内验证通过，1.1.0 启动无红字确认 |
| `MTOEWYStatPerfFix` | [边缘米莉拉养成属性查询性能修复](mods/MTOEWYStatPerfFix/README.md)，把 `StatExtension.GetStatValue` 全局 Postfix 换成 14 属性零分配分派器并缓存组件与 LoadID | 2026-11-13 新增，真实 DLL 60 项检查与 288 组属性值逐位对比通过，用户确认游戏内验证通过 |
| `DMSSRUnifiedFix` | [复乐园综合修复与优化](mods/DMSSRUnifiedFix/README.md)，属性/能力/渲染缓存、军团兼容、受体凝胶完整药效与自动用药、天灾死亡与尸体搬运修复、12 项审计修复、觉醒机兵零带宽控制组及实验性虹移装置原料过滤与安全移除 | 2026-11-16 新增，2026-11-17 升级 1.1.1，2026-11-19 升级 1.1.2，2026-11-20 升级 1.1.3，同日 1.1.4 对齐新版 DMSSR/Fortified 并退役已由上游实现的 `PathCostPatches`；真实 DLL 941 项 RED / 1,367 项 GREEN，21 个隔离阶段，另有启动换序、无军团、组合（52 个受控方法）与失效隔离检查；四个旧包归档，游戏内 QA 待做 |
| `DMSEMissileBaseFix` | [DMSE 导弹阵地穿梭机与重组远行队修复](mods/DMSEMissileBaseFix/README.md)，恢复清场后的敌方导弹阵地远行队重组（迷雾威胁 + 真无弹炮塔，保留活跃 SAM/CIWS 与 CE 弹匣保护），并让安全的 `CompMissileRackStorage` 导弹库存走真实地面战利品、远行队与穿梭机装载流程（上游已修复 `validLaunchTarget=false`） | 2026-11-28 升至 1.1.0 适配 `Fortified.*` 迁移与 4 类新版阵地，真实 DLL 58 项 RED / 94 项 GREEN 检查通过，1.1.0 启动无红字确认 |
| `VanillaFireModesPerfFix` | [Vanilla Fire Modes 性能修复](mods/VanillaFireModesPerfFix/README.md)，接管 VFM 预热与弹数补丁并删除每 tick 的 `ConditionalWeakTable` 清扫，改为从 `Verb.state` 与预热深度推导缓存有效性，安装失败回滚到 VFM 原补丁 | 2026-11-14 新增，48 项 RED/GREEN 检查与 285 组连发弹数对比通过，空闲时 0 次查表，游戏内 QA 待做 |
| `DMSLCommanderPerfFix` | [军团指挥官与侦察性能修复](mods/DMSLCommanderPerfFix/README.md)，用 `ThingDef` 标记集与读线程安全的弱引用 comp 缓存取代指挥官自主性扫描，消除 Overseer 查找的嵌套闭包分配，并按 `Game` 缓存 AXF12 侦察管理器 | 2026-11-14 新增，真实 DLL 13 项 RED / 41 项 GREEN 检查与 16 线程 Waylith 预绘制压力测试通过，游戏内 QA 待做 |
| `UnburnedDNAFPerfFix` | [Unburned 与 Do Not Avoid Fire 性能修复](mods/UnburnedDNAFPerfFix/README.md)，无火地图跳过 Unburned 的待命扫描、替换其强引用密封装备缓存，并修复 Do Not Avoid Fire 在 1.7 的寻路代价归属、危险成本、byref 转发与原生缓冲生命周期 | 2026-11-14 新增，31 项 RED / 60 项 GREEN、无 DNAF 29 项 GREEN、sidecar 先启动 60 项 GREEN 检查通过，游戏内 QA 待做 |
| `MechanitorBandwidthRelay` | [带宽转接基站](mods/MechanitorBandwidthRelay/README.md)，复用原版生物技术频带节点外观；同图配对后可跨图划拨空余带宽 | 1.7.5013 离线验证通过，2026-11-26 用户确认游戏内验证通过 |
| `DMSTributeCollectorFix` | [DMS 征募代理隔离修复](mods/DMSTributeCollectorFix/README.md)，将 `DMS_Caravan_TributeCollector` 的分类改离原版帝国专用 `TributeCollector` 事件随机池，保留 DMS 普通商队、呼叫许可与艾丽萨引用 | 2026-11-12 新增，纯 XML，88 项离线 RED/GREEN 检查通过，2026-11-26 用户确认游戏内验证通过 |
| `MonolynFemaleGay` | [墨诺灵全员女性同性恋](mods/MonolynFemaleGay/README.md)，在墨诺灵常规页与本补丁设置页共享额外开关，与遗传性禁欲互斥，使墨诺灵全员女性且同性恋、保留绝育（代谢 +1）并取消禁欲恋爱惩罚 | 2026-11-26 新增，真实 DLL 122 项 RED/GREEN 检查通过，2026-11-26 用户确认游戏内验证通过 |
| `RimIOTCompatFix` | [RimIOT 兼容与搬运修复](mods/RimIOTCompatFix/README.md)，精确撤除 8 项问题钩子以恢复原版/ASF/StorageRefillHysteresis 仓储搜索并守卫远程存取防脚下吐料、收窄重定向白名单、补齐货架/仓储组/区域同步与预留物品防瞬移，内置上游哈希哨兵 | 2026-11-29 新增，真实 DLL 81 项 RED/GREEN 检查通过，2026-11-30 游戏加载烟测通过 |
| `MonolynPerfFix` | [墨诺灵性能优化](mods/MonolynPerfFix/README.md)，针对 `ASEL.MonolynRace` 的 6 模块独立侧挂补丁：熔炉与提灯 stat 弱引用 60t 缓存、机械体建造带宽与洗礼池警报精准索引、`SetFaction` 亲属早退与离图入图兜底、光芒网络建拆合并/不动点早停/防环 DFS/框选去重、光芒伤害单遍 LOS 与多地图修正 | 2026-12-04 新增，真实 DLL 132 项 RED/GREEN 检查通过，2026-12-05 游戏加载烟测 6/6 模块激活 |

完整的上游 mod 历史本地镜像被有意排除。`archive/` 保留给已退役的实验（如 [ConduitRoomStatsFix](archive/ConduitRoomStatsFix/README.zh-CN.md)、[MTOEWYHealthInheritanceFix](archive/MTOEWYHealthInheritanceFix/README.md)、[Fix_WRMegaCorp_QuestPartCSC](archive/Fix_WRMegaCorp_QuestPartCSC/README.md)、[DMSSRSolitonChargeDecay](archive/DMSSRSolitonChargeDecay/README.md)，后者于 2026-11-13 在上游修复及作者确认重型停火清零设计后退役）；`tools/` 保留给非玩法补丁的诊断工具（如 [GizmoDiag](tools/GizmoDiag/README.zh-CN.md)）。

临时工具 [HaulDestinationTrace](tools/HaulDestinationTrace/README.md) 只记录工作台搬运目的地变化，不修复或掩盖异常；仅在明确授权后安装，捕获一次复现后停用。

必须留在第三方项目内部的改动，以小型恢复补丁的形式记录在 [`upstream-patches/`](upstream-patches/README.md) 中（[中文说明](upstream-patches/README.zh-CN.md)）。对创意工坊 mod 的直接 XML 修改也在那里描述，不会重新发布完整的第三方 mod。

## 维护与完整性校验

- 各补丁的日常维护要求、依赖更新后的复核项和退役信号，见 [MAINTENANCE.zh-CN.md](MAINTENANCE.zh-CN.md)。
- 所有保留 DLL 的 SHA-256 哈希记录在 [`checksums.sha256`](checksums.sha256)，可用于校验随 mod 提交的二进制是否与导入时一致。

## 关于依赖与更新

- 每个补丁的依赖（如 Harmony、CE、对应第三方 mod 及其 Workshop ID）写在该 mod 的 `About.xml` 里，安装前请先确认依赖已就位。
- 依赖 mod 更新后，补丁可能失效。请检查各补丁文档中的「退役信号」：如果上游已经内置了同样的修复，或补丁目标的方法签名已改变，就应停用对应补丁。

## 本地构建

见[中文构建说明](BUILDING.zh-CN.md)，[英文原版](BUILDING.md)保留。旧项目需要本地的游戏与创意工坊引用，这些不包含在仓库里。除非显式启用部署，构建不得部署到已安装的游戏。保留的 DLL 是备份产物，不能证明经过新构建或游戏测试。

## 许可

仓库整体没有统一许可证。各目录保留其补丁自带的许可证与署名信息。补丁引用的第三方项目仍受其自身许可证约束。上游补丁涉及的第三方许可与来源说明见 [`upstream-patches/LICENSES.md`](upstream-patches/LICENSES.md)（[中文说明](upstream-patches/LICENSES.zh-CN.md)）。
