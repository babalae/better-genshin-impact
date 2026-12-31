# 地图遮罩支持独立地图设计

> 状态：第 2 版，已实施，待游戏内验收 · 2026-12-22 · 关联：[遮罩窗口](mask-window.md)、[小地图分层 SIFT](minimap-layered-sift.md)、issue #4042

## 1. 目标

大地图遮罩和小地图遮罩原来只支持提瓦特。改造后支持全部 7 张地图：提瓦特、渊下宫、层岩巨渊·地下矿区、旧日之海、远古圣山、空之神殿、霜月。

1. 自动识别当前是哪张地图，不需要用户选择。
2. 米游社、HoYoLAB、空荧酒馆三个数据源都能显示独立地图的点位。
3. 已勾选的点位类型在所有地图通用，切换地图后不用重新勾选。
4. 只看提瓦特的用户，性能不比现在差。

不在本次范围内：

- 提瓦特大地图的地下分层识别，按楼层筛选点位。
- 没有底图的限时地图：金苹果群岛、三界路飨祭、琉形蜃境、希穆兰卡。
- 传送、寻路用到的大地图定位（`TpTask`）。

## 2. 结论

| 问题 | 结论 |
| --- | --- |
| 数据源有没有独立地图的点位 | 三个数据源都覆盖全部 7 张地图 |
| 坐标能否换算 | 每张地图各用一组“比例 + 偏移”，已全部标定（第 4 节） |
| 大地图怎么识别是哪张 | 用同一份截图特征依次匹配各地图底图，不用 OCR（第 6.2 节） |
| 小地图怎么识别是哪张 | 用现有的区域分类模型给出候选地图，再逐张定位（第 6.3 节） |
| 性能 | 匹配索引改为只建一次。提瓦特单次匹配从约 149 ms 降到约 7 ms，省下的时间足够匹配其他地图。实测识别一次共 13～101 ms |

梳理时发现空荧酒馆数据源有两个原有错误，已随本次改造一起修复：

1. **渊下宫的 1820 个点位画在了提瓦特地图上**。渊下宫（地区 15）没有排除，又套用了提瓦特的坐标公式。
2. **杜南纳深坑的 157 个点位没有显示**。它（地区 53）使用提瓦特坐标，却被误排除。

## 3. API 梳理

### 3.1 米游社与 HoYoLAB

两者是同一套接口，公开访问，不需要登录。

| | 米游社 | HoYoLAB |
| --- | --- | --- |
| 接口前缀 | `https://waf-api-takumi.mihoyo.com/common/map_user/ys_obc` | `https://sg-public-api-static.hoyolab.com/common/map_user/ys_obc` |
| Referer | `https://act.mihoyo.com/` | `https://act.hoyolab.com/` |
| 语言 `lang` | `zh-cn` | `en-us`、`pt-pt`、`es-es` 等 |

公共参数为 `app_sn=ys_obc&lang=…`。

| 接口 | 参数 | 用途 | 改造前是否使用 |
| --- | --- | --- | --- |
| `GET /v1/map/list` | 无 | 地图列表，`node_type=2` 才是真正的地图 | 否，`map_id` 写成固定对照表 |
| `GET /v3/map/info` | `map_id` | 底图尺寸、原点、版本 | 否，只用于标定 |
| `GET /v2/map/label/tree` | `map_id` | 点位类型树，含每类的点位数 | 是，固定 `map_id=2` |
| `GET /v3/map/point/list` | `map_id`、`label_ids`（一级分类） | 点位列表 | 是，固定 `map_id=2` |
| `GET /v1/map/point/info` | `map_id`、`point_id` | 点位详情 | 是，固定 `map_id=2` |

实测得到的规律：

- **类型树在每张地图上完全相同**（15 个分类、810 项，两个站点 ID 一致），只有 `point_count` 不同。所以勾选可以跨地图共用。
- 有 50 个类型在提瓦特的数量是 0，只在独立地图有点位，例如层岩巨渊的“流明晶石”。它们原来就在选择列表里，只是数量显示为 0。
- 点位 ID 不会跨地图重复，隐藏点位的记录不用改格式。
- 查询详情时 `map_id` 传错也会返回正确的点位，因此详情请求不用改。
- `x_pos`、`y_pos` 是相对底图原点的像素坐标，每张地图的比例和原点不同。
- 底图瓦片地址：`https://act-webstatic.mihoyo.com/ys-map-op/map/{map_id}/{map_version}/{x}_{y}_{级别}.webp`，级别为 `P0`、`N1`、`N2`、`N3`。只在标定时使用。

### 3.2 空荧酒馆

业务接口前缀为 `https://cloud.yuanshen.site/api`。

| 接口 | 用途 | 改造前是否使用 |
| --- | --- | --- |
| `POST /oauth/token`（不带 `/api`） | 用客户端凭据换取令牌，有效期约 30 分钟 | 是 |
| `GET /marker_doc/list_page_bin_md5`、`/list_page_bin/{md5}` | 点位档案，47 页，约 11 MB，13.1 万个点位 | 是，按 MD5 缓存到文件 |
| `GET /item_doc/list_page_bin_md5`、`/list_page_bin/{md5}` | 物品档案，2 页，5132 个物品 | 是 |
| `POST /item_type/get/list_all` | 物品类型 | 否，一级分类写在代码里 |
| `POST /area/get/list` | 地区列表 | 否，用手工排除表 |
| `GET /icon_doc/all_bin_md5`、`/icon_doc/all_bin` | 图标档案 | 只用了 `all_bin` |

要点：

- **没有单独的刷新令牌**。客户端凭据模式的返回值里没有 `refresh_token`，过期后重新登录即可，现有代码就是这样做的。需求里“刷新密钥”的链接与登录链接相同；文档中真正的刷新接口只用于账号密码模式。
- 点位不直接带地区，要经过 `点位.itemList[].itemId → 物品.areaId` 得到。
- 同一种物品在每个地区各有一个 ID，现有代码按名称合并成一项显示。
- `item.specialFlag` 是位标记：1 传送点位、2 自定义图标、4 洞口点位。
- `marker.extra` 有 `underground`（地下楼层）和 `iconOverride`（自定义图标）等字段。文档中 `iconOverride` 的字段是 `tag`、`minZoom`、`maxZoom`，现有模型 `IconOverrideVo` 写的是 `id`，与文档不符。本次功能用不到，不改。

### 3.3 地图对照表

| `MapTypes` | 米游社 / HoYoLAB `map_id` | 点位数 | 酒馆地区 ID | 点位数 |
| --- | ---: | ---: | --- | ---: |
| Teyvat | 2 | 90441 | 其余全部地区（含 53） | — |
| Enkanomiya | 7 | 1657 | 15 | 1820 |
| TheChasm | 9 | 1151 | 4 | 1347 |
| SeaOfBygoneEras | 34 | 719 | 32 | 773 |
| AncientSacredMountain | 36 | 808 | 48 | 1537 |
| TempleOfSpace | 37 | 807 | 55 | 1238 |
| MoonCanon | 40 | 1030 | 56 | 1129 |

酒馆继续排除的地区：

- 7、25、42：父级分组，本身没有点位。
- 8、10 金苹果群岛，16 三界路飨祭，26 琉形蜃境，43 希穆兰卡：没有底图或是限时活动。

## 4. 坐标换算

所有地图都符合同一个公式，只是参数不同：

```text
游戏坐标 = 偏移 - 比例 × 网页坐标
```

| 地图 | 米游社比例 | 偏移 X | 偏移 Y | 酒馆比例 | 偏移 X | 偏移 Y |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Teyvat（现有值，不改） | 1 | -749.75 | 2322 | 0.75 | 396.125 | -619.9375 |
| Enkanomiya | 1 | 199 | 269 | 0.25 | 1157 | 478 |
| TheChasm | 1 | 544 | 604 | 0.25 | 1155 | 478 |
| SeaOfBygoneEras | 1 | 4000 | 1444 | 0.5 | 3341 | -654.5 |
| AncientSacredMountain | 1 | -152 | 225 | 0.5 | 264 | -1092 |
| TempleOfSpace | 1.05305 | 416 | 166.15 | 0.5067 | 64.7 | -1530.5 |
| MoonCanon | 1.7417 | 6920.8 | -614.6 | 1 | 7697 | -2188 |

标定方法与结果：

- **米游社**：下载官方底图瓦片，与 BetterGI 底图做特征配准。比例为 1 的四张地图，残差中位数约 0.1 单位。空之神殿和霜月的官方底图有缩放，再用传送点校准。
- **酒馆**：用 `tp.json` 的传送点校准，误差中位数 1.5～2.6 单位，个别点最大 13.7 单位。
- **交叉核对**：两个数据源的同名点位换算后，系统偏差不超过 2.2 单位。参数与 PR #3948 独立标定的结果一致。

> 不能只用米游社的传送点标定。它的传送点图标在层岩巨渊、远古圣山、旧日之海整体偏离实际位置约 8～17 单位，其他点位没有这个问题。这三张地图的米游社传送点显示时会略有偏移，属于数据源自身误差，不做修正。

## 5. 改造前的情况

| 位置 | 现状 | 需要改动 |
| --- | --- | --- |
| `MapMaskTrigger.ProcessBigMapCompute` | 固定匹配提瓦特底图 | 识别地图 |
| `MapMaskTrigger.ProcessMiniMapCompute` | 固定按提瓦特定位 | 识别地图 |
| `BigMapTeyvat256Layer.GetBigMapRect` | 局部匹配失败后全图匹配，每次重建索引；匹配点达到 7 个就算成功 | 复用索引，校验结果 |
| `IMaskWindowMapState` | 只有视口，不知道属于哪张地图 | 视口带上所属地图 |
| `MaskWindowViewModel` | 大、小地图共用一份点位 | 地图变化时重新取点位 |
| `MaskMapPointService` | 接口没有地图参数，请求、缓存键、坐标换算都固定提瓦特 | 增加地图参数 |
| `GameWebMapCoordinateConverter` | 只有提瓦特的参数 | 改为第 4 节的参数表 |
| `KongyingTavernApiService.MaskMapItemTypeExcludedAreaIds` | 手工排除表，有两处错误 | 改为地区与地图对照表 |

两个画布控件（`PointsCanvas`、`MiniMapPointsCanvas`）只按视口投影，与具体地图无关，不用改。

## 6. 设计

### 6.1 总体流程

```text
截图 ─→ MapMaskTrigger（后台线程）
          ├─ 大地图界面：BigMapSceneLocator  ─┐
          └─ 主界面：    MiniMapSceneLocator ─┴→ 所属地图 + 视口
                                                   │
                               IMaskWindowMapState（一次写入）
                                                   │
                               MaskWindowViewModel（UI 线程）
                                  ├─ 地图没变：只更新视口
                                  └─ 地图变了：清空点位 → 按新地图取点位
                                                   │
                               IMaskMapPointService.GetPointsAsync(地图, 勾选项)
```

职责划分：

- 两个 Locator 只回答“在哪张地图、什么位置”，不涉及点位和界面。
- 点位服务只负责“某张地图的某些类型有哪些点位”，不涉及识别。
- ViewModel 负责在地图变化时把两者对上。

### 6.2 大地图：识别所属地图

新增 `GameTask/MapMask/BigMapSceneLocator.cs`，由 `MapMaskTrigger` 持有。

步骤：

1. 截图缩小到 480 像素宽，提取一次特征（约 14～24 ms）。
2. 先匹配最近一次识别到的地图，大地图和小地图的识别结果都算；没有则从提瓦特开始。这只影响匹配顺序，不影响结果。
3. 失败后，用同一份特征依次匹配其他地图，第一个通过校验的就是结果。
4. 全部失败则发布空视口，隐藏点位，与原来一致。

**索引只建一次。** 原来每次匹配都重建 FLANN 索引，这是主要开销。改为每张地图第一次用到时建立，之后复用：

| 底图 | 特征数 | 原来（每次重建） | 建一次索引 | 复用索引 |
| --- | ---: | ---: | ---: | ---: |
| 提瓦特 256 | 42311 | 149 ms | 136 ms | 7.4 ms |
| 霜月 | 65964 | 226 ms | 210 ms | 6.9 ms |

以上在开发机上用 Python OpenCV（4 线程）测得，只用于比较量级。其余 5 张地图各只有约 3700～8900 个特征，开销更小。复用索引后，提瓦特不再需要“先局部、后全图”，`_prevRect` 及其锁可以删除。

内存方面，独立地图的特征和索引只在提瓦特第一次匹配失败时才加载。全部加载后，估算最多增加约 120 MB；只看提瓦特约增加 22 MB。索引由触发器持有，截图器停止后随触发器一起回收；不在停用时立即释放，因为后台线程可能还在匹配。

**结果校验。** 使用现有的 `Feature2DExtensions.KnnMatchTransform`，全部满足才算成功：

| 条件 | 取值 | 原因 |
| --- | --- | --- |
| 内点数 | ≥ 12 | 与小地图全局定位一致 |
| 等比缩放、无旋转 | 偏差 ≤ 10% | 错误匹配的内点最多有 19 个，但缩放接近 0 或带旋转，靠这条排除 |
| 视口宽度 | 200～12000 游戏单位 | 沿用现有上下限，换算成游戏单位 |
| 视口中心 | 在底图范围内 | |

**实测结果**（35 张真实大地图截图，已写成单元测试）：

- 渊下宫 3 张、霜月 4 张、提瓦特地表 7 张全部识别正确。视口中心与独立计算的真值基本相差不到 1.5 个游戏单位。
- 其余 21 张难图没有一张认错地图，都是隐藏点位：
  - 霜月的纯海面 1 张，纹理太少。
  - 渊下宫的八衢姬之地 2 张，当前底图包缺少这座岛。换成新底图后能正确识别，见第 9 节。
  - 提瓦特的地下分层 18 张，改造前就不支持，不在本次范围内。
- 索引建好后，识别成功用时 13～101 ms；7 张地图全部失败用时约 26～210 ms。首次用到全部地图时，加载和建索引共约 1 秒，在后台线程进行。

**没有选择的方案**

| 方案 | 不选的原因 |
| --- | --- |
| OCR 右下角的地图名 | 依赖游戏语言，要维护多语言文本；打开点位详情面板时名称会被挡住，实测截图已确认 |
| PR #3948 的多级并行匹配 | 性能问题，维护者已否决 |
| 用户手动选择地图 | 增加操作，传送后容易忘记切换 |

### 6.3 小地图：识别所属地图

新增 `GameTask/MapMask/MiniMapSceneLocator.cs`，持有现有的 `NavigationInstance`，并记住当前地图。

1. 已知当前地图：只在该地图内定位，与原来的流程相同。
2. 没有当前地图或定位失败：调用一次分类模型，取概率最高的 2 张地图，依次定位，成功的成为当前地图。地图的概率是它全部分区的概率之和。
3. 这 2 张都失败时，再试一次提瓦特，避免分类出错时提瓦特用户反而定位不到。
4. 都失败：隐藏点位，等下一帧。

分类模型已经覆盖 7 张地图的 212 个分区，原来只是把其他地图的结果过滤掉了。`MiniMapRegionClassifier` 增加一个方法，不用换模型：

```csharp
/// <summary>返回最可能的若干张地图，按概率从高到低排列。</summary>
public IReadOnlyList<MapTypes> ClassifyMaps(Mat miniMap, int count);
```

- 模型资源缺失时只按提瓦特定位，与改造前一致。
- 定位方式沿用用户设置的 `MapMatchingMethod`，与寻路一致。两种方式的底图坐标系相同，视口可以直接使用。
- 小地图不参考大地图识别到的地图，因为玩家可以在大地图里查看别的地图。

可行性：从 5 张独立地图的底图上各随机裁 150 块测试，正确地图排第 1 的比例为 95%～100%，排进前 2 的为 100%。单元测试还模拟了在 5 张地图之间连续传送，每次都在第 1 帧切换成功（34～94 ms），之后每帧 5～8 ms。**这些都是从底图裁出的合成图片，结果偏乐观**；目前没有独立地图的真实小地图截图，霜月也没有测试。

### 6.4 遮罩状态：视口带上所属地图

```csharp
/// <summary>视口及其所属地图。两者必须一起更新，避免把点位画到别的地图上。</summary>
/// <param name="MapType">所属地图</param>
/// <param name="Rect">该地图底图坐标下的视口，空矩形表示不显示</param>
public readonly record struct MaskMapViewport(MapTypes MapType, Rect Rect);

public interface IMaskWindowMapState
{
    void Update(bool? isInBigMap = null, MaskMapViewport? bigMap = null, MaskMapViewport? miniMap = null);
    void Reset();
}
```

`MaskWindowMapSnapshot` 的两个视口字段同样改为 `MaskMapViewport`。

### 6.5 ViewModel：地图变化时切换点位

ViewModel 增加 `_pointsMapType`，表示当前点位属于哪张地图，初始为提瓦特。`ApplyMapSnapshot` 的规则：

1. 在大地图界面取大地图视口，否则取小地图视口，作为活动视口。
2. 活动视口为空时不切换地图，避免识别失败时来回加载。
3. 活动视口的地图与 `_pointsMapType` 不同：先清空点位，再按新地图加载。
4. 画布只接收地图与 `_pointsMapType` 相同的视口，否则给空矩形。

加载沿用现有的版本号和取消机制，但结果写回界面前要再检查一次是否已取消。否则快速切换地图时，旧地图的点位可能在取消之后才写入。

### 6.6 点位服务

```csharp
/// <summary>查询指定地图上已勾选类型的点位。</summary>
Task<MaskMapPointsResult> GetPointsAsync(MapTypes mapType, IReadOnlyList<MaskMapPointLabel> selectedItems, CancellationToken ct = default);

/// <summary>查询指定地图上各类型的点位数，键为类型 ID。</summary>
Task<IReadOnlyDictionary<string, int>> GetPointCountsAsync(MapTypes mapType, CancellationToken ct = default);
```

**坐标换算**：`GameWebMapCoordinateConverter` 改为按“数据源 + 地图”查参数表，内容见第 4 节。

**米游社 / HoYoLAB**：请求带上 `map_id`，点位列表的缓存键由固定的 `2` 改为实际的 `map_id`。类型树按地图缓存 5 小时，请求失败不缓存。

**空荧酒馆**：

- 新增 `KongyingAreaMap`，用第 3.3 节的对照表替换排除表。未登记的新地区仍按提瓦特处理，与原来一致；游戏新增独立地图时需要登记。
- 取点位时，只保留属于当前地图的物品 ID。
- 物品列表的缓存键升级为 `area-filter-v2`。

**选择列表的点位数**：原来显示的是提瓦特的数量。改为打开选择列表，或在列表打开时切换地图，用 `GetPointCountsAsync` 刷新为当前地图的数量。类型列表本身不重新加载，勾选状态不受影响。

### 6.7 已保存的勾选和隐藏记录

- 文件和格式都不变，不按地图拆分。
- 酒馆的合并项用组内最小的物品 ID 作为标识。纳入新地区后，1111 个合并项中有 30 个的标识会变小，按旧标识会找不到。恢复时先按标识找，找不到再找 `LabelIds` 包含旧标识的合并项。

## 7. 影响范围

| 模块 | 改动 |
| --- | --- |
| `GameTask/MapMask/` | 新增两个 Locator；`MapMaskTrigger` 改为调用它们，删除 `_prevRect` |
| `GameTask/Common/Map/MiniMap/MiniMapRegionClassifier.cs` | 新增 `ClassifyMaps` |
| `GameTask/Common/Map/Maps/MapManager.cs` | 地图缓存改为并发字典，因为多个后台线程会同时加载不同的地图 |
| `Core/Recognition/OpenCv/FeatureMatch/` | 新增 `IndexedTrainFeatures`；`KnnMatchTransform` 支持已建好索引的特征 |
| `Core/Mask/` | 视口带上所属地图 |
| `Model/MaskMap/GameWebMapCoordinateConverter.cs` | 改为参数表 |
| `Service/MaskMapPointService.cs`、`Service/Tavern/` | 增加地图参数，替换地区排除表 |
| `ViewModel/MaskWindowViewModel.cs` | 切换点位、刷新数量、恢复勾选 |

不受影响：传送、寻路、录制使用的接口和行为不变；没有新增设置项。

`Core/Mask` 新引用了 `GameTask` 下的枚举 `MapTypes`。它只是枚举，不带其他依赖，因此直接引用，不另建一份。

## 8. 实施步骤

以下步骤已于 2026-12-22 全部完成。

1. **点位数据**：坐标参数表、地区对照表、点位服务的地图参数、勾选恢复。酒馆的两个原有错误在这一步修复。
2. **遮罩状态与 ViewModel**：视口带地图，地图变化时切换点位。
3. **大地图识别**：`BigMapSceneLocator`。
4. **小地图识别**：`ClassifyMaps` 与 `MiniMapSceneLocator`。
5. **收尾**：选择列表按当前地图显示数量；同步更新 `minimap-layered-sift.md` 第 6 节和 `mask-window.md` 第 5.5 节。

## 9. 测试与验收

单元测试使用已有的 `Test/BetterGenshinImpact.UnitTest/Assets/MapMask`：

| 测试 | 内容 |
| --- | --- |
| 坐标换算 | 用 12 份 `web-anchors-*.json`、`tavern-anchors-*.json` 逐张地图核对。第 4 节的参数已核对过：酒馆误差中位数 1.5～2.6、最大 13.7 单位；米游社在层岩巨渊、远古圣山、旧日之海的传送点 Y 方向固定偏 8～17 单位，这三张的容差要放宽到 25 单位 |
| 点位服务 | 用替身接口检查：请求带正确的 `map_id`；渊下宫归独立地图，杜南纳深坑归提瓦特，三界路飨祭被排除；点位数按地图统计；失败不缓存 |
| 大地图识别 | 用现有截图检查地图类型和视口位置；难图允许识别不到，但不能认错地图 |
| 小地图识别 | 真实的提瓦特截图；合成图模拟连续传送、识别失败后恢复 |
| 遮罩状态 | 视口与所属地图一起更新，只有地图变化时也会通知 |

ViewModel 依赖 WPF 的 `Application`，放进常规单元测试会影响其他测试，因此用一次性测试单独验证，未保留在仓库中。已确认：切换后旧点位立即清空；旧请求晚返回不会覆盖新点位；识别失败不会重新加载；标识变小的勾选能恢复；数量随地图变化；关闭大地图后恢复小地图所在地图的点位。

**需要补充的素材**

- **大地图截图**：层岩巨渊、旧日之海、远古圣山、空之神殿目前一张都没有，识别效果未经验证。旧日之海在传送功能中因纹理太少而优先用传送点图标定位，风险最高；如果特征匹配不够，再复用 `SeaOfBygoneErasMap` 的传送点匹配。
- **小地图截图**：6 张独立地图都没有。
- **渊下宫底图**：补全隐藏岛的新底图已于 2026-12-05 提交到 `bettergi-libraries`，但 NuGet 最新的 `BetterGI.Assets.Map` 1.0.28 还不包含它。已核对新旧底图尺寸相同、坐标完全对齐，八衢姬之地能识别到正确位置；发布新包后只需升级版本号，代码和坐标参数不用改。

**游戏内验收**

1. 在大地图里切换 7 张地图，点位与游戏图标对齐，切换后没有上一张地图的残留点位。
2. 人在渊下宫，打开大地图查看提瓦特再关闭，小地图恢复显示渊下宫的点位。
3. 传送进出独立地图后，小地图点位自动切换。
4. 三个数据源各验证一遍。

## 10. 已确认的决定

1. 选择列表的数量改为当前地图的数量。
2. 限时地图和没有底图的地图继续排除。
3. 缺少的截图不影响开发，这几张地图靠游戏内验收。
