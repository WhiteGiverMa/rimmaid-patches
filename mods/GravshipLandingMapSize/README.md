# 逆重飞船落地点尺寸选择 / Gravship Landing Map Size

[English](#english)

为 RimWorld 1.7 + Odyssey（奥德赛）逆重飞船新增**单次航程落地点地图尺寸选择器**，在不改动世界默认尺寸（`World.info.initialMapSize`，如主基地 `325×325`）的前提下，让每次起飞前都能在世界地图「选择着陆地点」界面自由选择原版预设尺寸。

## 功能与边界

- **起飞前选点 UI 接入**：在飞船控制台触发起飞、进入世界地图「选择着陆地点」（`TilePicker`）时，于底部「取消 / 下一步」栏正上方绘制紧凑的落地图尺寸选择条，并实时显示当前选中地块的预计生效尺寸。
  - 「查看范围」（`launching: false`）与非飞船的世界选点界面不显示、不触发。
  - 提供「沿用世界默认」与原版全部标准预设尺寸（`200×200`、`225×225`、`250×250`、`275×275`、`300×300`、`325×325`；开启游戏「测试地图大小」偏好时自动包含 `350×350`、`400×400`）。
  - Mod 设置中可配置每次打开选点界面时的初始默认档位，以及是否在 `Map Preview` 窗口显示参考角标。
- **最小作用面，零全局污染**：
  - Harmony transpiler 仅替换 `GravshipUtility.ArriveNewMap` 中读取 `WorldInfo.initialMapSize` 的唯一基础默认值指令。
  - **绝不修改** `Find.World.info.initialMapSize`，主基地、已生成地图（走 `ArriveExistingMap`）、远行队定居、露营点、口袋地图全部保持原样。
  - 原版后续的 `WorldObjectDef.overrideMapSize`（如太空据点 `200`、小行星 `250`、营地 `200`）、`canResizeToGravship`（空白轨道动态尺寸）、以及 `Site.PreferredMapSize` / `MainSitePartDef.minMapSize`（任务点最小尺寸下限）原封不动继续生效。
- **起飞前船体安全下限预检**：
  - 按飞船有效底层结构的真实跨度 `Bounds.Size`（而非 `maxX`/`maxZ` 局部坐标）计算保守安全边长：`max(Width, Height) + 46`（覆盖两侧 `NoBuildEdgeWidth = 10`、清场外圈 `2` 及随机碎石清场块/推进器尾焰排斥区余量）。
  - 低于安全下限的预设档位在起飞前直接置灰禁选并提示所需最小尺寸，避免落图时 `GenStep_ReserveGravshipArea.SetStartSpot` 采样全部失败导致着陆标记与确认栏无法出现。
- **跨航行存读档持久化**：
  - 选定尺寸随 `GameComponent_GravshipLandingSize` 序列化保存：起飞脱离母图时从 `Building_GravEngine` 转移至飞行中的 `Gravship`，在世界地图飞行途中存读档或触发 `AbortLanding` 迫降重选地块均不丢失；着陆完成或取消选点后自动清理，存档时自动剔除陈旧 ID。
- **Map Preview（1.13.3）可选联动**：
  - 未安装 `Map Preview` 时零硬依赖运行。
  - 安装 `Map Preview`（`m00nl1ght.mappreview`）时，仅在飞船起飞选点激活期间通过反射接入 `MapSizeUtility.MapSizeTransforms`，使预览窗口与种子重随窗口按该地块实际落图尺寸渲染；同一地块切换尺寸时调用 `NotifyWorldChanged` / `RefreshPreview` 立即作废旧缓存与异步请求。
  - 在预览窗口左上角叠加当前尺寸与「地形参考（不含飞船清场）」提示，明确预览不包含 `ReserveGravshipArea` 的飞船清场步骤。

## 依赖与失效信号

- 必需依赖：`Harmony`（`brrainz.harmony`）、`Odyssey`（`ludeon.rimworld.odyssey`）。
- 可选联动：`Map Preview`（`m00nl1ght.mappreview`，`loadAfter`）。
- 失效与退役信号：
  - 若 RimWorld 更新改动了 `GravshipUtility.ArriveNewMap` 中 `WorldInfo.initialMapSize` 的单次加载结构或移除了 `CompPilotConsole.StartChoosingDestination_NewTemp` / `TilePicker`，本补丁启动时会自检回滚并在日志输出 `[GravshipLandingMapSize]` 错误提示，不强行打入残缺补丁。
  - 若未来原版 Odyssey 原生加入单次飞船落地图尺寸选择，可停用并退役本补丁（移除后旧存档仅在首次读档提示一次缺失 `GameComponent` 警告，保存后即彻底干净）。

## 构建与离线验证

```powershell
dotnet build mods/GravshipLandingMapSize/Source/GravshipLandingMapSize.csproj -c Release
dotnet run --project mods/GravshipLandingMapSize/Validation/Validation.csproj -c Release -- mods/GravshipLandingMapSize
dotnet run --project mods/GravshipLandingMapSize/Validation/Validation.csproj -c Release -- mods/GravshipLandingMapSize --without-mappreview
```

---

<a id="english"></a>

## English Summary

Adds a per-flight landing map size selector to RimWorld 1.7 Odyssey's "Choose where to land" (`TilePicker`) interface without modifying `World.info.initialMapSize` or existing maps.

- Offers "World default" and all vanilla presets (`200x200`–`325x325`, plus `350x350`/`400x400` when `Prefs.TestMapSizes` is enabled), with a configurable initial default in Mod Settings.
- Replaces only the base `WorldInfo.initialMapSize` load in `GravshipUtility.ArriveNewMap`, keeping `overrideMapSize`, `canResizeToGravship`, `Site.PreferredMapSize`/`minMapSize`, `ArriveExistingMap`, and non-gravship map generation untouched.
- Enforces a conservative pre-takeoff hull floor (`max(Bounds.Size.x, Bounds.Size.z) + 46`) and persists the chosen size across in-flight saves via `GameComponent_GravshipLandingSize`.
- Optionally synchronizes `Map Preview` via `MapSizeUtility.MapSizeTransforms` and `MapPreviewAPI.NotifyWorldChanged`, invalidating stale same-tile previews and adding a terrain-reference badge.
