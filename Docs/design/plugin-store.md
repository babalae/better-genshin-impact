# 插件页改版与插件商店

> 第 3 版，已确认；第 9 节步骤 1–6 已实现（2026-12-04；步骤 6 在 `bettergi-plugins` 仓库，首次发布前需配置 CNB 仓库与密钥）。本文取代 [plugin-system.md](plugin-system.md) 中尚未实现的 13.1“浏览”标签、14.2“从 NuGet 安装”、14.3“检查更新”和 12 节的 `PackageSources`、`IncludePrerelease`：浏览和检查更新改用 JSON 索引，NuGet 只作为安装包的下载来源之一。插件宿主、加载、安装器、可插拔机制不变。
>
> 第 2 版改动：去掉“功能选择”标签；索引的安装包支持指向 NuGet（3.1）；第 11 节的问题已确认。
>
> 第 3 版改动：功能选择从“已安装”顶部移到插件详情页，只列该插件提供的能力（2.3）；卡片状态显示插件是否正被使用（2.2）；明确区分宿主提供的插件详情页与插件自己提供的设置（2.3）。

## 1. 背景与目标

现在的插件页是一列 `CardExpander`：只有名称、版本、状态文字，没有图片，看不出插件是做什么的；也没有在线获取插件的入口，只能从文件安装。

目标：

1. 插件有封面和图标，已安装插件和商店里的插件都以卡片网格展示。
2. 新增插件商店：从一个 JSON 索引拉取商店信息（插件列表、封面、说明、版本、下载地址），支持浏览、搜索、按分类筛选、查看详情、安装、更新。
3. 支持切换商店源：内置官方源（国内、国外各一个），用户可以添加自定义源。
4. 首版不做：评分评论、下载量统计、自动更新、插件之间的依赖、推荐横幅（索引中预留字段，见 [第 10 节](#10-以后)）。

### 为什么用 JSON 索引浏览，而不是 NuGet

原设计用 NuGet v3 协议浏览。改为 JSON 索引浏览的原因如下；安装包本身仍可以从 NuGet 下载（3.1）：

| | JSON 索引 | NuGet |
| --- | --- | --- |
| 封面、截图、分类、长说明 | 直接写在索引里 | nuspec 只有一个图标，其余都没有 |
| 国内访问 | 索引和安装包可以放 CNB 等任何静态托管，换源就是换一个地址 | nuget.org 国内慢，国内可用的 v3 源少 |
| 服务端 | 静态文件，CI 生成 | 依赖 NuGet 服务 |
| 实现量 | 一次 GET + 反序列化 | 服务索引、搜索、版本列表三类接口 |

官方插件继续同时发布 zip 和 nupkg，索引中的一个版本可以列出多个安装包来源（GitHub/CNB Release 的 zip、nuget.org 的 nupkg），按顺序尝试。`.nupkg` 也仍可从文件安装（[plugin-system.md 14.1](plugin-system.md#141-从本地文件安装)）。

## 2. 页面结构

插件页改为两个标签，标题栏只保留通用操作：

```text
插件                                                    [从文件安装] [打开插件目录]
[ 已安装 3 ]  [ 商店 ]
```

- 默认打开“已安装”；没有插件时默认打开“商店”。
- 不单独设“功能选择”标签：它只有一两行，而且只有装了插件才有得选，单独一个标签既空又容易被忽略。改为放在插件详情页中，在“用哪个插件”的上下文里选择，见 2.3。
- 权限提示不再常驻页面顶部，移到安装确认框和商店的源选择旁（第三方源时显示），减少视觉噪音。首次进入插件页时在“已安装”顶部显示一次可关闭的提示条（`InfoBar`）。
- 子实例：隐藏“商店”标签和安装、更新、卸载按钮（与 [plugin-system.md 第 16 节](plugin-system.md#16-多实例) 一致）。
- “刷新”按钮移到各标签内部：“已安装”刷新扫描插件目录，“商店”重新拉取索引。

### 2.1 商店

```text
商店源 [ 官方（CNB）        ▾ ] [⚙]       🔍 [ 搜索插件名称、作者、说明        ]   [⟳]
[全部] [OCR 模型] [传送] [界面语言] [工具]                       更新于 12-04 10:20

┌──────────────────┐ ┌──────────────────┐ ┌──────────────────┐
│                  │ │                  │ │                  │
│    封面 16:9     │ │    封面 16:9     │ │    封面 16:9     │
│ [官方]           │ │ [官方]   [已安装]│ │ [第三方]         │
├──────────────────┤ ├──────────────────┤ ├──────────────────┤
│ ▣ PaddleOCR V5   │ │ ▣ 实验传送       │ │ ▣ 某插件         │
│ BetterGI · 1.2.0 │ │ BetterGI · 1.0.0 │ │ 作者 · 0.3.0     │
│ PP-OCRv5 检测与… │ │ 来自 PR #3697 …  │ │ 一句话说明……     │
│ 两行截断         │ │                  │ │                  │
│          [安装]  │ │   [更新到 1.1.0] │ │ 需要 BetterGI ≥… │
└──────────────────┘ └──────────────────┘ └──────────────────┘
```

- 卡片宽度固定（约 260），按页面宽度自动换行（`WrapPanel`，插件数量在百以内，不需要虚拟化）。
- 卡片右下角按钮按状态变化：`安装` / `更新到 x.y.z` / `已安装`（禁用态）/ `下载中 42%`（带进度条，可取消）/ 不兼容时显示原因文字而不是按钮。
- 封面左上角是来源标记：内置源显示“官方”，自定义源显示“第三方”；右上角显示“已安装”“可更新”。
- 点击卡片其他区域进入详情（2.3）。
- 状态：加载中显示骨架卡片；失败显示原因、“重试”和“切换商店源”；有缓存时先显示缓存并在顶部注明“离线数据，更新于 …”。

### 2.2 已安装

```text
ⓘ 插件拥有与 BetterGI 相同的系统权限（管理员），请只安装可信来源的插件。      [✕]

[⟳ 刷新]                                                 1 个可更新  [检查更新]
┌──────────────────┐ ┌──────────────────┐
│    封面 16:9     │ │    封面 16:9     │
│           [可更新]│ │                  │
├──────────────────┤ ├──────────────────┤
│ ▣ PaddleOCR V5   │ │ ▣ 实验传送       │
│ 1.0.0 · BetterGI │ │ 1.0.0 · BetterGI │
│ ● 已启用·用于OCR │ │ ● 加载失败：…    │
│ [⚙] [⋯]    [开关] │ │ [⚙] [⋯]    [开关] │
└──────────────────┘ └──────────────────┘
```

- **状态行同时说明插件是否正被使用**，代替原来的功能选择总览：
  - 已启用且有实现被选中：“已启用 · 用于 OCR 模型”（多项时用顿号连接）；
  - 已启用但没有实现被选中：“已启用 · 未被使用”，用次要颜色，提示用户进详情选择；
  - 只提供界面语言、游戏语言的插件：“已启用”，语言在设置页选择；
  - 问题状态（加载失败、不兼容）照旧用警示色。
- 卡片与商店同样的尺寸和封面，底部换成：状态（彩色圆点 + 文字，问题状态用警示色）、设置按钮（有设置界面时）、更多菜单（打开目录、主页、更新、卸载）、启用开关。
- 有更新时卡片角标“可更新”，更多菜单中出现“更新到 x.y.z”；顶部汇总“N 个可更新”。
- 点击卡片进入详情；详情页与商店共用（2.3）。
- 封面来源顺序：插件目录内的封面（清单 `cover`）→ 当前商店源中同标识插件的封面 → 生成的占位封面。

### 2.3 详情

详情在插件页内切换显示（左上角“← 返回”），不新开窗口，商店和已安装共用一个视图：

```text
← 返回
┌────────────────────────────────────────────────────────────────────┐
│                         封面（宽屏，最高 240）                        │
└────────────────────────────────────────────────────────────────────┘
▣  PaddleOCR V5 中文                                  [更新到 1.2.0] [⋯]
   BetterGI · 官方 · OCR 模型                          已安装 1.0.0 · 已启用 [开关]

┌ 功能 ──────────────────────────────────────────────────────────────┐
│ OCR 模型   识别游戏界面文字使用的模型   [ PP-OCRv5 中文 · PaddleOCR V5 中文 ▾ ] │
│            （回退时：所选实现来自未启用的插件，当前使用 PP-OCRv6。）      │
├ 插件设置 ──────────────────────────────────────────────────────────┤
│ 由插件提供的设置界面，在单独的窗口中打开。          [⚙ 打开插件设置]   │
└────────────────────────────────────────────────────────────────────┘

[截图 1] [截图 2] [截图 3]  →（横向滚动，点击放大）

说明                                        │ 信息
（README，Markdown 渲染）                     │ 标识      ppocr_v5
                                            │ 最新版本  1.2.0（2026-11-30）
更新日志                                     │ 大小      38.4 MB
1.2.0  ……                                   │ 兼容      BetterGI 0.66.3 及以上
1.1.0  ……                                   │ 提供的功能 OCR 模型（PP-OCRv5 中文）
                                            │ 主页      github.com/…
                                            │ 来源      官方（CNB）
```

- **两类设置要分开**：
  - “功能”和顶部的启用开关、更新、卸载是 BetterGI 对插件的管理，界面由主程序提供，所有插件都一样；
  - “插件设置”是插件自己的参数（`PluginSettingsView`，见 [plugin-system.md 11.5](plugin-system.md#115-插件上下文与设置)），界面由插件提供。详情页只放一个说明和“打开插件设置”按钮，仍在现有的 `PluginSettingsWindow` 弹窗中打开，不嵌进详情页，避免插件界面和主程序界面混在一起、样式和保存方式不一致。插件没有设置界面时这一块隐藏。
- **功能**：列出该插件提供实现的每个可插拔能力，每行是完整的 `PluggableItemViewModel` 选择框（与设置页的 OCR 选择相同）：选项包括内置和其他插件的实现，所以在这里也能改回内置或换成别的插件。
  - 实现由扫描程序集得到，从未启用过的插件不知道提供了什么，这一块显示“启用插件后可以在这里选择它提供的功能”；
  - 只提供界面语言、游戏语言的插件，这一块改为一行说明“在 设置 › 界面语言 / 游戏语言 中选择”；
  - 选择保存在 `PluginConfig.Selections`，与设置页 OCR 选择是同一份，任一处修改另一处自动刷新（已有机制）。
- **启用后询问是否使用**：在卡片或详情页打开开关后，如果插件只为一个能力提供了一个实现、且当前没有选中它，询问“插件“X”提供了 OCR 模型“PP-OCRv5 中文”，是否立即使用？”。提供多个实现时不询问，卡片显示“已启用 · 未被使用”，由用户在详情页选择。
- 只在商店中有：显示“安装”。只在本地有（手动复制、从文件安装、或当前源没有）：没有截图和更新日志，只显示清单信息。
- 说明使用现有的 `MarkdownView`，图片走 `IRemoteImageService`。
- “提供的功能”只有已启用过的插件才知道（实现由扫描程序集得到），商店插件不显示这一行；索引可以用 `categories` 粗略说明。

### 2.4 商店源管理

点击源选择框旁的 [⚙] 打开对话框：

```text
商店源                                                         ✕
  ● 官方（CNB）        https://cnb.cool/…/store.json      内置
  ○ 官方（GitHub）     https://raw.githubusercontent…     内置
  ○ 我的源             https://example.com/store.json      [删除]
  名称 [        ]  地址 [                         ]  [添加]
  ⚠ 第三方源中的插件未经 BetterGI 审核，插件拥有管理员权限，请只添加可信的源。
                                                         [关闭]
```

- 地址只接受 `https`（`http://localhost` 例外，方便本地调试索引）。
- 添加时先拉取一次索引校验格式，失败不添加。
- 内置源不能删除、不能修改。

## 3. 商店索引格式 store.json

索引用 `Global.ManifestJsonOptions`（System.Text.Json，snake_case，未知字段忽略）读取，与插件清单一致。

```json
{
  "schema_version": 1,
  "name": "BetterGI 官方插件",
  "updated_at": "2026-12-04T02:20:00Z",
  "nuget_source": "https://api.nuget.org/v3/index.json",
  "categories": [
    { "id": "ocr", "name": "OCR 模型" },
    { "id": "teleport", "name": "传送" },
    { "id": "language", "name": "界面语言" }
  ],
  "plugins": [
    {
      "id": "ppocr_v5",
      "name": "PaddleOCR V5 中文",
      "summary": "PP-OCRv5 检测与中文识别模型，也能识别英文和日文。",
      "authors": ["BetterGI"],
      "categories": ["ocr"],
      "homepage": "https://github.com/babalae/bettergi-plugins",
      "icon": "ppocr_v5/icon.png",
      "cover": "ppocr_v5/cover.png",
      "screenshots": ["ppocr_v5/shot-1.png"],
      "readme": "ppocr_v5/README.md",
      "versions": [
        {
          "version": "1.2.0",
          "sdk_version": "0.66.3",
          "max_host_version": "",
          "released_at": "2026-11-30",
          "changelog": "- 修复……",
          "packages": [
            {
              "url": "https://cnb.cool/bettergi/bettergi-plugins/-/releases/download/v1.2.0/ppocr_v5-1.2.0.zip",
              "mirrors": ["https://github.com/babalae/bettergi-plugins/releases/download/v1.2.0/ppocr_v5-1.2.0.zip"],
              "size": 40265318,
              "sha256": "3f1c…"
            },
            {
              "nuget": { "id": "BetterGI.Plugin.PpOcrV5" },
              "size": 40281702,
              "sha256": "9a07…"
            }
          ]
        }
      ]
    }
  ]
}
```

| 字段 | 必填 | 规则 |
| --- | --- | --- |
| `schema_version` | 是 | 目前为 1。高于程序支持的版本时提示“请更新 BetterGI 后使用此商店源” |
| `name`、`updated_at` | 否 | 源的显示名（源列表中用户填写的名称优先）、索引生成时间 |
| `categories` | 否 | 分类标签；插件引用未声明的分类时忽略该分类 |
| `plugins[].id` | 是 | 与插件清单 `id` 规则相同，索引内唯一，重复时只取第一个 |
| `plugins[].name`、`summary` | 是 | `summary` 一句话，卡片上最多两行 |
| `icon`、`cover`、`screenshots`、`readme` | 否 | 图标 1:1（建议 128×128）；封面 16:9（建议 640×360）；PNG 或 JPEG，单张不超过 1 MB |
| `nuget_source` | 否 | 默认的 NuGet v3 服务索引地址，安装包来源 `nuget` 没写 `source` 时使用；不写时为 `https://api.nuget.org/v3/index.json` |
| `versions` | 是 | 按版本从高到低排列，建议只保留最近几个版本。`sdk_version`、`max_host_version` 与插件清单含义相同。只放正式版：带预发布后缀（如 `1.2.0-beta.1`）的版本，客户端直接忽略 |
| `versions[].patch` | 否 | 这个版本是否为补丁插件，默认 `false`。决定“补丁”标记和安装说明；与安装包内清单不一致时取消安装。见 [patch-plugin.md 11.2](patch-plugin.md#112-商店) |
| `versions[].packages` | 是 | 安装包来源，至少一个，按顺序尝试，前一个下载失败（网络错误、校验不一致）再试下一个。每项是 `url` 或 `nuget` 二选一，见 3.1 |
| `packages[].size`、`sha256` | 是 | 该来源实际下载到的文件的大小和 SHA256，下载时校验，不一致视为下载失败。也可以写 `sha512` 代替 `sha256` |
| `packages[].mirrors` | 否 | 只用于 `url`：与主地址内容完全相同的备用地址，主地址失败后依次尝试 |

- **相对地址**：所有地址可以写相对路径，相对于索引文件本身的地址解析。这样镜像源只要把整个目录原样同步过去，不用改索引内容。
- **选版本**：忽略预发布版本，取第一个与当前 BetterGI 兼容（[plugin-system.md 10.2](plugin-system.md#102-兼容性检查)）的版本作为“可安装版本”；没有兼容版本时卡片显示“需要 BetterGI x.y.z 及以上”或“不支持当前版本”。
- **大小限制**：索引不超过 5 MB；单个安装包仍受安装器 1 GB 解压上限约束。
- **名称与说明只有一种语言**：首版不做多语言字段，索引写什么显示什么。

### 3.1 安装包来源

一个来源是下面两种之一：

| 写法 | 下载地址 | 文件格式 |
| --- | --- | --- |
| `"url": "…/ppocr_v5-1.2.0.zip"` | 直接使用，可带 `mirrors` | 按地址的扩展名判断，`.zip` 或 `.nupkg` |
| `"nuget": { "id": "BetterGI.Plugin.PpOcrV5", "source": "…" }` | 由 NuGet 服务索引解析，见下 | `.nupkg` |

`nuget` 来源不写版本号，使用所在 `versions[]` 条目的 `version`。下载地址的解析（`NuGetPackageResolver`）：

1. GET 服务索引（`source`，没写时用索引根的 `nuget_source`），取 `PackageBaseAddress/3.0.0` 资源地址。同一服务索引在本次运行中只请求一次。
2. 拼出 `{PackageBaseAddress}/{包标识小写}/{版本小写}/{包标识小写}.{版本小写}.nupkg`。所有 v3 源都支持这个地址，不需要搜索服务。
3. 交给 `IDownloadService` 下载，与 `url` 来源相同：校验大小和哈希，保存为 `.nupkg` 扩展名，`InspectPackage` 按 [plugin-system.md 9.3](plugin-system.md#93-安装包格式) 从包内 `plugin/` 目录读取。

注意：nuget.org 收到包后会加上仓库签名，用户下载到的文件与 CI 本地打出的 nupkg 字节不同，哈希也不同。所以 `nuget` 来源的 `size`、`sha256` 必须按 nuget.org 上的文件计算（3.3）。

安装时额外核对：`nuget` 来源中，包内清单的 `package_id` 与 `nuget.id` 一致（不区分大小写）。

### 3.2 插件清单的变化

`plugin.json` 的 `icon` 不再忽略，并新增 `cover`，都是插件目录内的相对路径，供“已安装”离线显示：

| 字段 | 必填 | 规则 |
| --- | --- | --- |
| `icon` | 否 | 插件目录内的相对路径，不能含 `..`。1:1 PNG |
| `cover` | 否 | 插件目录内的相对路径，不能含 `..`。16:9 PNG 或 JPEG |

`manifest_version` 不变：这两个字段都是可选的，旧版本程序读取时忽略。

### 3.3 索引的生成

官方索引在 `bettergi-plugins` 仓库中由 CI 生成，作者不手写版本条目：

```text
bettergi-plugins/
└─ store/
   ├─ store.base.json          源名称、分类、插件顺序（plugin_order）
   └─ ppocr_v5/
      ├─ store.json            summary、categories、screenshots 等商店专有信息
      ├─ icon.png、cover.png、shot-*.png
      ├─ README.md
      └─ CHANGELOG.md          每个版本一节（## 1.2.0），作为版本条目的 changelog
```

实现：`bettergi-plugins` 的 `tools/store/store_index.py` 与 `.github/workflows/store.yml`。推送 main 和 PR 时只生成预览，在 main 上手动运行并勾选“发布”时才上传和推送。已在索引中的版本不重复上传；每个插件保留最近 5 个版本；等待 nuget.org 超时（45 分钟）的版本先只写 zip 来源，下次发布时补上 `nuget` 来源。`icon.png`、`cover.png` 同时打进插件目录并写入 `plugin.json`。

发布时 CI：

1. 构建插件，打 zip 和 nupkg；
2. zip 发布到 CNB 与 GitHub 的 Release，nupkg 推送到 nuget.org；
3. 等 nuget.org 可以下载后，下载一次推送的包，计算 `size` 和 `sha256`（原因见 3.1 的注意）；
4. 用 `plugin.json` 的名称、版本、`sdk_version`，加上 `store/<id>/store.json`，合成版本条目，追加到 `versions` 头部。来源顺序：zip（CNB 主地址，GitHub 作 `mirrors`）在前，`nuget` 在后。预发布版本不进索引；
5. 把 `store.json` 和图片推到 `bettergi-plugins` 仓库的 `store` 分支，CNB、GitHub 各一份，目录结构相同。

CNB raw 有单文件大小限制，所以安装包只放 Release 和 nuget.org，不放进 git。

## 4. 商店源与配置

`PluginConfig` 去掉原计划的 `PackageSources`、`IncludePrerelease`，新增：

```csharp
/// <summary>用户添加的商店源。内置源写在代码中，不保存在配置里。</summary>
public ObservableCollection<PluginStoreSourceConfig> CustomStoreSources { get; set; } = [];

/// <summary>当前选中的商店源标识，为空或找不到时使用第一个内置源。</summary>
[ObservableProperty] private string _selectedStoreSourceId = string.Empty;
```

```csharp
/// <summary>用户添加的商店源。</summary>
public partial class PluginStoreSourceConfig : ObservableObject
{
    /// <summary>源标识，添加时生成（custom_ + 短 GUID）。</summary>
    [ObservableProperty] private string _id = string.Empty;

    /// <summary>显示名称。</summary>
    [ObservableProperty] private string _name = string.Empty;

    /// <summary>索引地址。</summary>
    [ObservableProperty] private string _url = string.Empty;
}
```

内置源（索引放在 `bettergi-plugins` 仓库的 `store` 分支）：

| 标识 | 名称 | 地址 |
| --- | --- | --- |
| `official_cnb` | 官方（CNB） | `https://cnb.cool/bettergi/bettergi-plugins/-/git/raw/store/store.json` |
| `official_github` | 官方（GitHub） | `https://raw.githubusercontent.com/babalae/bettergi-plugins/store/store.json` |

- **信任级别由源决定，不由索引声明**：内置源中的插件标“官方”，自定义源中的标“第三方”。索引自己写的任何“官方”“已验证”字段都不采信。
- 默认源：界面语言为简体中文时用 `official_cnb`，否则用 `official_github`。用户切换后记住选择。
- 切换源只影响浏览和检查更新，不影响已安装插件。

## 5. 分层与类

```text
Core/Plugins/Store/                         （宿主内部类型，不进开发包；模型与服务为 public 以便依赖注入，其余 internal）
├─ PluginStoreIndex.cs          索引模型：PluginStoreIndex、StoreCategory、StorePlugin、StorePluginVersion、StorePackageSource、StoreNuGetPackage
├─ PluginStoreSource.cs         源（标识、名称、地址、是否内置）、内置源列表、地址规则；PluginStoreException
├─ PluginStoreIndexParser.cs    解析并校验索引：格式版本、相对地址、过滤预发布与不合格条目、版本排序
├─ PluginStoreClient.cs         拉取一个源的索引，成功时写离线缓存，失败时退回缓存
├─ NuGetPackageResolver.cs      把 nuget 来源解析为 nupkg 下载地址；服务索引按地址缓存到本次运行结束
├─ PluginPackageDownloader.cs   按来源顺序下载安装包，失败换下一个来源；返回本地文件路径与实际使用的来源
└─ PluginStoreService.cs        源列表与切换、自定义源增删、当前索引与加载状态、选版本、可更新判断、README；IndexChanged 事件

ViewModel/Pages/Plugins/
├─ PluginsPageViewModel.cs      标签切换、详情的打开与返回、卸载、从文件安装、打开目录、可更新数量；关联已安装插件与商店条目
├─ PluginInstallFlow.cs         检查包 → 确认 → 安装 → 询问启用 → 询问是否使用，从文件和从商店共用
├─ PluginStoreViewModel.cs      源选择、搜索、分类筛选、加载与离线状态、商店卡片列表
├─ StorePluginItemViewModel.cs  商店卡片：标记、可安装版本、安装 / 更新 / 下载进度与取消
├─ InstalledPluginItemViewModel.cs  已安装卡片：状态（含“用于 …”）、启用开关、插件设置、更新、卸载
├─ PluginDetailViewModel.cs     详情：合并商店条目与已安装条目，README、截图、更新日志、信息；该插件相关的 PluggableItemViewModel 列表
├─ PluginArtwork.cs             封面与图标：本地文件优先、远程图片其次，以及占位底色与名称
├─ PluginStoreSourcesViewModel.cs、IPluginStoreSourcesDialog.cs  源管理对话框
└─ PluginText.cs                界面文字翻译的简写

View/Controls/Plugins/          （PluginsPage 只做标题、标签与详情的容器）
├─ InstalledPluginsView.xaml、PluginStoreView.xaml、PluginDetailView.xaml（含功能选择）
└─ PluginCardStyles.xaml        卡片样式、封面 / 横幅 / 图标模板、卡片网格面板，由各视图显式合并
View/Windows/PluginStoreSourcesWindow.xaml、PluginStoreSourcesDialog.cs
```

依赖方向：View → ViewModel → `Core/Plugins/Store` + `Core/Plugins/Hosting` → `Infrastructure`（下载、缓存、HTTP）。`Core/Plugins/Store` 不引用 WPF 类型；封面的解码放在 ViewModel 层（`IRemoteImageService` 返回 `ImageSource`）。

### 5.1 PluginStoreClient

1. 用 `HttpClientNames.Default` 客户端 GET 索引，跟随“网络与代理”设置；响应超过 5 MB 中止。
2. 反序列化后校验：`schema_version`、必填字段、`id` 规则、地址只能是 http/https；不合格的插件条目丢弃并记日志，不影响其他条目。
3. 以索引地址为基准把所有相对地址解析为绝对地址。
4. 成功后把原始 JSON 写入 `Data/Cache/PluginStore/<源标识>.json`，文件修改时间即拉取时间。不放在 `FileCache` 的分区里，因为它是离线数据而不是可随时清理的缓存。
5. 失败时返回缓存（标记为离线数据）；没有缓存则返回错误。

### 5.2 PluginStoreService（单例）

- `CurrentSource`、`Index`、`IsLoading`、`IsOffline`、`Error`、`LastUpdated`，在界面线程上使用。
- `RefreshAsync()`：进入商店标签、点击刷新、切换源时调用；同一时间只进行一次。进入“已安装”标签时也会在后台调用一次（距上次超过 1 小时才真正请求），用于显示可更新。
- `GetInstallable(StorePlugin)`：按 3 节规则选版本，没有可安装版本时给出不兼容原因。
- `GetUpdate(manifest, pendingVersion)`：当前源中同标识插件的可安装版本高于已安装版本（以及已安装待重启的版本）时返回它。

### 5.3 从商店安装

1. 点击“安装”或“更新到 x.y.z”。
2. 确认框：名称、标识、版本（更新时“当前 → 新”）、大小、作者、来源（源名称，自定义源时加“此插件来自第三方源，未经 BetterGI 审核”）、权限提示。
3. `PluginPackageDownloader` 按 `packages` 顺序下载：`nuget` 来源先经 `NuGetPackageResolver` 得到地址；每个来源用 `IDownloadService` 下载，新增下载分类“插件”，`ExpectedSize`、`ExpectedHash`、`Mirrors` 取自该来源，`MaxBytes` 1 GB，`Origin = "插件商店"`。一个来源失败（含解析失败、校验不一致）就换下一个，全部失败时提示每个来源的失败原因。卡片显示进度，可以取消。
4. `PluginManager.InspectPackage`，再核对清单的 `id`、`version` 与索引条目一致，`nuget` 来源还要核对 `package_id`（3.1），不一致时拒绝安装（防止索引与安装包对不上）。
5. 从 `PluginInstallFlow` 的安装步骤继续：安装、已加载时提示重启后生效、新插件询问是否立即启用。
6. 删除下载的安装包。

## 6. 封面与图片

- 远程图片（商店封面、图标、截图、README 图片）走 `IRemoteImageService`，新增缓存分区 `plugin-store`（“插件商店图片与说明”，30 天），README 也缓存在这里。
- 本地图片（清单 `icon`、`cover`）由 `PluginArtwork` 一次读入内存（不锁定文件，卸载时能删除目录），限制 5 MB 且必须在插件目录内，用 `ImageSourceDecoder` 解码并冻结。
- 图片在卡片创建时异步加载，加载前和失败时显示占位封面。
- **占位封面**：按插件标识的哈希从一组主题色中取纯色底色，左下角放插件名称（没有图标时图标位置放名称首字）。同一插件每次颜色相同，没有封面的插件也能区分。
- 封面统一按 16:9 `UniformToFill` 裁切，顶部两角圆角与卡片一致。

## 7. 界面实现要点

- 卡片用 `Border` + 共享样式实现（背景 `CardBackgroundFillColorDefaultBrush`、描边 `CardStrokeColorDefaultBrush`、悬停时 `CardBackgroundFillColorSecondaryBrush`），封面、名称、说明区域是去掉外观的 `Button`，绑定打开详情命令，可以用键盘聚焦和回车打开，不写代码后置。
- 标签用 WPF-UI 的 `TabControl` 样式，选中项下方加强调色指示条（与账号记录页一致）；“已安装”标签头的数量用 `Run` 绑定，`Mode=OneWay`。
- 所有只读绑定显式 `Mode=OneWay`；开关 `Mode=TwoWay`。
- 拆出的 UserControl 只使用自身或显式合并的资源字典，不依赖 `PluginsPage.Resources`（AGENTS.md 的子视图资源规则）；卡片样式放到 `View/Controls/Plugins/PluginCardStyles.xaml` 由各视图合并。
- 列表按 `IsDetailOpen` 隐藏，详情只在打开时创建；返回时列表的标签和筛选条件不变。
- 界面文本用 `{i18n:T ...}`；插件名称、说明、分类名来自清单和索引，原样显示。

## 8. 安全

在 [plugin-system.md 第 15 节](plugin-system.md#15-安全) 的基础上：

- 官方、第三方由源是否内置决定（第 4 节）。
- 商店的每个安装包来源都必须有 `size` 和哈希，下载时校验；`nuget` 来源同样校验，不因为来自 NuGet 就放宽。清单 `id`、`version` 必须与索引一致。
- 地址只接受 http/https；README 渲染时不执行脚本（`MarkdownView` 本来就不支持），链接只打开 http/https，用系统浏览器打开，不打开本地文件。
- 不自动下载或更新，安装和更新都需要用户点击并确认。

## 9. 实施步骤

1. **页面改版（不联网）**：清单 `icon`、`cover`；`PluginImageLoader` 与占位封面；`PluginCard`；两个标签的结构；功能选择移入详情页，卡片状态显示“用于 …”，启用后询问是否使用；“已安装”卡片网格与详情页（只有本地信息）；抽出 `PluginInstallFlow`。
2. **商店浏览**：索引模型、`PluginStoreClient`、`PluginStoreService`、内置源；商店标签的列表、搜索、分类、加载与离线状态；详情页合并商店信息。
3. **安装与更新**：下载分类、`PluginPackageDownloader`（`url` 来源）、从商店安装、“已安装”中的可更新标记与更新。
4. **NuGet 来源**：`NuGetPackageResolver`，`nuget` 来源的下载与 `package_id` 核对。
5. **源管理**：自定义源的添加、删除、切换，第三方标记与提示。
6. **插件仓库**：`bettergi-plugins` 增加 `store/` 目录与 CI 生成索引（含推送 nuget.org 后回算哈希），为现有 6 个 OCR 插件、实验传送、意大利语插件补封面和说明。

每步完成后单独可用：第 1 步就能改善现有页面；第 2 步之前商店标签不显示。

实现情况（2026-12-04）：步骤 1–5 已在本仓库完成，单元测试见 `Test/BetterGenshinImpact.UnitTest/CoreTests/PluginTests/PluginStoreTests.cs`；步骤 6 已在 `bettergi-plugins` 仓库完成（9 个插件的商店信息、封面与图标，构建与发布工作流），首次发布 `store` 分支之前官方源读取失败，商店显示错误提示。

## 10. 以后

- 推荐横幅：索引增加 `featured: ["id", …]`，商店顶部显示大封面轮播。
- 排序（最近更新、名称）、只看可更新。
- 导航栏“插件”项在有更新时显示小红点。
- 插件之间的依赖、自动更新（与 plugin-system.md 的范围一致，暂不做）。

## 11. 已确认的决定

1. 官方索引放在 `bettergi-plugins` 仓库的 `store` 分支，CNB 与 GitHub 各一份；安装包放两边的 Release，不放进 git（2026-12-04 确认）。
2. 官方插件继续发布 nupkg，推送到 nuget.org；索引中作为 `nuget` 来源列在 zip 之后（3.1、3.3）。清单的 `package_id` 用于核对 `nuget` 来源。
3. 商店不提供预发布版本的插件：CI 不把预发布版本写进索引，客户端也忽略带预发布后缀的版本（第 3 节）。
4. 首版索引的名称和说明只支持一种语言。
