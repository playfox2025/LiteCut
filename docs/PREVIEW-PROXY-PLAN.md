# 预览代理体验改造方案（已实施：Alpha_v0.9.2，2026-12-28）

> 状态：**已实施**（2026-12-28，随测试版 `Alpha_v0.9.2` 发布；设计稿定于 2026-12-20 15:15，原写「只定方案，未改代码」）。实施记录见 `issues.md` I-120、`docs\REPORT.md`、`docs\VERIFY.md` T21。与 GitHub issue #2 合并处理的结果：本稿范围（预览来源/代理体验/后台按需生成/播放让路）已落地；#2 的 4K 原画首播顿挫、音频主时钟/PTS 调度仍未做，留待后续。
> 用户原话（12-20 15:12）：「预览代理的设置应该像皮肤和语言设置一样，而且应该在新建之后立刻刷新，在预览框下的快捷选择按钮同步更新，且可以在设置用鼠标直接拖动更改顺序。预览的自动建议改成原画。然后你再按照你的想法改善一下预览代理修的使用体验。建议：先想，后边和issue#2一起改」

## 0. 现状（为什么改）

现在有**两套互不通气的东西**：

| | 预览框下快捷栏「预览画质」 | 设置→通用「预览代理」 |
|---|---|---|
| 选项 | 自动 / 高 (1080p) / 中 (720p) / 低 (480p) | 预设列表 1080p / 720p / 540p / 自定义（最多 12 个，至少留 1 个） |
| 实际作用 | 只改**解码画布上限**：泵出帧尺寸（自动=1280×720，高=1920×1080，中=1280×720，低=854×480）与停播单帧的提取上限 | 导入时把每个视频**同步转码**成 H.264 代理（`Config\proxies\{assetId}.mp4`，1920×1080@30，veryfast/crf 26），导入期间弹模态进度框、锁住主窗口（`IsEnabled=false`） |
| 何时生效 | 立刻，重取当前帧 / 重启泵 | 「对之后新导入的视频生效（已有代理沿用旧文件）」——现实里文件名只有 `{assetId}.mp4`，存在就复用，改了预设也不重建 |
| 界控件 | `QualityCombo`，启动时 `BuildQualityCombo()` 建一次 | ComboBox + 名称/宽/高/帧率 输入框 + 「保存修改 / 添加为新预设 / 删除预设」，只有点按钮才落盘 |

具体毛病：

1. **「自动」名不副实**：不是智能选档，就是写死的 1280×720 上限；用户最想要的其实是「别折腾，给我看原画」。
2. **快捷栏和设置里的预设对不上**：快捷栏是 自动/高/中/低，设置里叫 1080p/720p/540p；快捷栏根本没读预设，设置里加/删/改/排序也不会影响它（`QualityCombo` 只在 `MainWindow` 构造时建一次，没有刷新入口）。
3. **设置页不像皮肤/语言**：语言 `LanguageList`、皮肤 `SkinList` 都是 ListBox，**点一下立刻生效**、有提示、有「刷新 / 打开文件夹」；代理却是「下拉框 + 填数字 + 保存修改」的老式表单，改了还得点按钮，也没有排序。
4. **每导入一个视频就同步转码**，和有没有选代理无关（默认「自动」也照转）：这就是 issue #2 的「导入 4 分钟 2K 要 ~2 分钟」，日志 `proxy-built … 85,257 ms`。转码期间主窗被模态框锁死。
5. 代理和「画质」脱节：选了「高」却可能在放 720p 代理；选了「中」却用 1080p 代理的帧被压进 1280×720 画布。

相关代码（实施时改这些）：`src\LiteCut.Core\Prefs\Preferences.cs`、`src\LiteCut.App\MainWindow.xaml.cs`（`BuildQualityCombo` 1022、`PausedPreviewSize` 1244、`PumpSize` 1342、`GenerateProxiesAsync` 353、`StartPlaybackVideo` 1347）、`src\LiteCut.App\SettingsWindow.xaml(.cs)`（`LoadProxySettings` 区间 57–207、`LanguageList_SelectionChanged`、`SkinList_SelectionChanged`）、`src\LiteCut.Core\Media\ProxyService.cs`（`PreviewPath`、`BuildArgs`、`TranscodeAsync`）、`src\LiteCut.App\Media\FrameService.cs`、`src\LiteCut.App\Playback\PlaybackVideoPump.cs`、`src\LiteCut.Core\I18n\Strings.*.json`。

## 1. 目标与原则

1. **一个概念：预览来源 = 原画 ｜ 某个代理预设**。快捷栏选的就是「现在用哪个来源预览」；设置里管的就是这些来源的清单。不再有独立的「画质」档位。
2. **默认「原画」**：`自动` 一词删掉。原画 = 直接用原素材解码，最清晰；不选代理就不转码、不占代理磁盘。
3. **设置页照皮肤/语言**：ListBox 列表，**点选即生效**，有提示文字、有「打开代理文件夹」；不是表单 + 保存按钮。
4. **单一事实源 + 即时同步**：设置列表、预览框快捷选择器、实际取帧/播放三处读的是同一份 `Preferences`。任何增/删/改/移，三处立刻一致，不重启，下次启动保持。
5. **按需转码、不挡导入**：和 issue #2 一起，把代理生成从导入主链路里拿出来（后台队列、可取消、有进度、失败回退原画）。
6. 现有 I-121 修好的「播放帧比例」不能回退（原画、代理两条路径都要测）。

## 2. 数据模型

### 2.1 偏好（`preferences.json`）

- 新增 `PreviewSource`：`"original"` 或某个预设的 `Id`。默认 `"original"`。
- `ProxyPresets`：已有。**列表顺序即显示顺序**（设置列表、快捷选择器同一顺序）；拖动改序 = 改这个 List 的顺序并保存。
- `ProxyPresetId` / `ProxyWidth` / `ProxyHeight` / `ProxyFps`：`ProxyPresetId` 由 `PreviewSource` 取代；宽/高/帧率不再是独立设置，按当前选中的预设派生（仅为兼容旧文件保留字段，`Normalize()` 时同步成选中预设的值）。
- `PreviewQuality`（auto/high/medium/low）：旧字段，只读迁移、不再写回。

**迁移规则（启动 Normalize 时做一次）**：

| 旧值 | 新 `PreviewSource` |
|---|---|
| `auto`（或空/未知） | `original` |
| `high` | 预设 `1080p`（存在的话），否则 `original` |
| `medium` | 预设 `720p`，否则 `original` |
| `low` | 预设 `540p`，否则 `original` |

默认预设仍是 `1080p` / `720p` / `540p`（`Id` 不变，方便迁移）。用户机器上的 `previewQuality = "medium"` → 升级后变成「720p」代理。

### 2.2 素材（`Asset`）

现在是 `ProxyPath`（单个路径）。改成：

- 新增 `Dictionary<string, string>? Proxies`：预设 `Id` → 代理文件路径。
- 代理文件名带规格：`proxies\{assetId}-{w}x{h}@{fps}.mp4`（例如 `ast_xxx-1280x720@30.mp4`）。规格写进文件名，**改了预设的宽高/帧率就等于换了文件**，旧代理不会像现在这样被「文件存在就复用」；只改名字不重建。
- 旧字段 `ProxyPath` 与旧文件 `proxies\{assetId}.mp4`：保留读兼容，不删项目里已有数据。旧文件规格无法确认（历史上改过预设也不会重建），视为旧缓存，由「清理」回收；新逻辑不拿它冒充新规格的代理。升级后默认原画，按需重建即可。

### 2.3 解析（纯逻辑，放 Core 便于单测）

```
PreviewSourceResolver.Resolve(asset, prefs)
  -> { Path, IsProxy, CanvasWidth, CanvasHeight }
```

- `PreviewSource == "original"` → `asset.Path`，原画路径。
- `PreviewSource == 预设 Id` 且 `Proxies[Id]` 存在 → 代理路径，画布 = 预设尺寸。
- 预设 Id 无效 → 当原画。
- 预设有效但该素材还没有代理 → **先回退原画路径**（界面显示「正在生成 …」），代理就绪后自动换过去。

## 3. 设置页：「预览代理」区（照皮肤/语言重做）

位置不变（设置 → 通用，语言下面，和语言同一页）。样子照 `SkinList` / `LanguageList`：一个 ListBox + 提示 + 底部按钮行 + 状态/校验行。

```
预览代理
  把常用规格存成预设；点一下立即切换。原画 = 直接解码原素材，最清晰。

  ┌──────────────────────────────────────────────────────────┐
  │  原画 · 直接解码原素材                     [使用中]        │  ← 固定第一行：钉住，不可拖、不可删、不可改
  │  ≡ 1080p · 1920×1080 @ 30 fps                            │
  │  ≡ 720p  · 1280×720  @ 30 fps                            │
  │  ≡ 540p  · 854×480   @ 30 fps                            │
  └──────────────────────────────────────────────────────────┘
  名称 [720p          ]   尺寸 [1280] × [720]   帧率 [30]
  [新建预设] [复制] [删除] [打开代理文件夹] [清理未使用代理]        [恢复默认]
  已占用 128 MB · 3 个素材有 720p 代理                      ← 状态/校验行（同 SkinIssues）
```

- **点一下即生效**：单击任一预设行 → `PreviewSource = 该预设 Id` → 立刻保存偏好 → 广播事件；该行显示「使用中」。没有「保存修改 / 应用 / 启用」按钮。单击「原画」行同理切回原画。
- **原画行固定在第一行**，带「≡」的才是可拖的预设；名称/尺寸/帧率输入框只对预设行可编辑（选中原画行时置灰或清空）。
- **新建预设**：点「新建预设」→ 立即在列表末尾加一条并选中、激活（默认名「新预设 1」· 1920×1080 @ 30 fps，名称输入框聚焦并全选，直接打字改名）。**一侧列表 + 快捷选择器同时出现这一项并选中它**。等同一键新建；也可以同时提供「复制」把选中预设克隆一份。
- **编辑**：选中行后改下方 名称 / 宽 / 高 / 帧率。回车或失焦即提交（校验 160–7680 × 160–4320、帧率 1–120、名称不重复；不合法就还原并提示）。改了宽/高/帧率 → 代理规格变了，标记需重建（见 §5）。改名只改标签。
- **删除**：删掉选中预设；若删的是当前在用的，自动回退「原画」并两处同步；可以删到一个预设不剩（原画永远在，不再需要「至少保留一个」）。代理文件进清理/回收。
- **鼠标拖动改顺序**：在列表里按住某行上下拖，拖时显示插入指示线（或行半透明跟随），松手即改顺序并保存；快捷选择器顺序同时变；使用中的项不变。键盘兜底：`Alt+↑/↓` 移动选中行；也可在右键菜单放「上移 / 下移」。原画行钉顶不参与。
- **打开代理文件夹**：`Config\proxies`，照「打开语言/皮肤文件夹」的写法。
- **清理未使用代理**：删掉不在任何 `Asset.Proxies` 里的代理文件（已删预设的、旧版 `{assetId}.mp4` 的），并显示释放了多少 MB；状态行显示当前占用。
- **提示文字**（替换现在的 `settings.proxy.hint`，现文案「对之后新导入的视频生效（已有代理沿用旧文件）」已过时）：
  「点选预设立即切换预览来源。原画直接解码原素材，画质最好；4K/高码率原画在部分机器上可能不跟手，可切到代理。选中的代理对尚未生成它的视频会在后台生成，完成前先以原画显示。」
- 「最多 12 个预设」「至少保留一个」两条限制：12 个保留（纯防手滑）；「至少保留一个」随原画常驻取消。

## 4. 预览框下的快捷选择器

- 把「预览画质 → 自动 / 高 (1080p) / 中 (720p) / 低 (480p)」换成 **「预览来源 → 原画 / 1080p / 720p / 540p / …（按设置里的顺序）」**。
- 标签与预设名一致（`{Name}`），下拉项可带规格小字 `720p · 1280×720 @ 30`（或 tooltip）。当前播放/暂停都显示它。
- 列表由 `MainWindow` 从 `App.Prefs.ProxyPresets` 实时构建，订阅偏好变更事件（见 §6）；`PreferenceChanged` 时重建并选中 `PreviewSource`，带 `_syncing` 防重入。
- 选中的一刻：保存 `PreviewSource` → 立刻 `RequestPreview(当前播放头)` 重取停播帧（连同 `FrameService` 缓存键会因路径/尺寸不同自然区分）→ 若正在播放，帧泵按新来源重启（音频不动）。不需要重启软件。
- 状态行左边文字照旧（「已暂停 / 播放中」），右边是这个选择器；在设置里点选另一项时快捷栏立即跟着变，反之亦然。

## 5. 原画 / 代理 的渲染与「没有代理时」的行为

- **停播单帧**：从解析出的来源文件取帧（`FrameService.ExtractAsync` 目前传 `ProxyService.PreviewPath(asset)`——改成传解析后的路径）。原画：从原素材取（宽高上限仍按面板×DPI 夹在合理范围，例如 ≤1920×1080，不会放大到 4K）；代理：从代理文件取，上限就按代理尺寸。
- **播放帧泵**：输入文件 = 解析后的路径。原画：画布上限沿用现有「高」档 1920×1080 以内按原比例缩放（2580×1080 → 1920×804 这种），**不加 pad**（I-121 的修法保留：出帧就是内容比例）；代理：画布按代理实际尺寸出帧。这样停播与播放、原画与代理在预览台上占的画面区域一致，不会再「一按播放就缩小」。
- **选中的预设还没生成代理**：
  - 画面继续用原画（不黑屏、不报错），状态行显示「正在生成 720p 代理… 45%」（带取消）；
  - 后台完成后自动切换成代理（重取当前帧 / 重启泵到代理路径），状态提示「720p 代理已就绪」；
  - 生成失败（素材损坏、磁盘满）→ 保持原画，状态行/日志 `proxy-failed`，不弹模态框。
- 图片、音频素材不受影响（照旧）。
- 快捷栏上方或状态行在**原画播放持续掉帧**时给一句轻提示：「画面卡顿？试试切换到 720p 代理」——不自动切，只建议（是否加这条实施时可按体验取舍）。
- 仍保留 `ProxyService.PreviewPath` 作为旧调用兼容，但预览链路不再直接用它，统一走 `PreviewSourceResolver`。

## 6. 同步链路（实现要点）

- `Preferences`（或 `App`）加一个事件，例如 `App.PreviewSettingsChanged`（改动来源：`PreviewSource`、`ProxyPresets` 的增删改序）。所有写入方都走同一个 helper（保存 + 广播）：设置页列表点选、新建、改名、改规格、删除、拖动排序、恢复默认、清理；主窗快捷选择器选择。
- `MainWindow` 订阅 → `RebuildPreviewSourceSelector()`（重建 ComboBox 项并选中当前）→ 若正在播放，`EnsurePlaybackVideo` 需要感知「来源变了」重启泵；不停播则 `RequestPreview(PlayheadUs)` 重取帧。
- `SettingsWindow` 订阅（或自己改完直接刷新）→ 重建 ListBox、保持选中行、刷新占用/状态行。
- 两个窗口同一进程；当前 `SettingsWindow` 在 `MainWindow` 里创建，直接回调 `Owner` 或走 `App` 事件都行；建议走 `App` 事件，别让设置窗持有主窗引用。
- 偏好保存沿用 `App.SavePrefs()`（已处理失败提示/日志）。`Normalize()` 保证加载后 `PreviewSource` 一定有效。

## 7. 代理生成与体验（和 issue #2 一起）

这是「改善使用体验」的主体，也是 #2 里「导入慢」的根治：

1. **导入不再等代理**：`ImportAsync` 里去掉 `_ = GenerateProxiesAsync(imported)` 这条同步转码；导入素材立刻进素材箱/时间线，可马上剪。去掉 `ProxyDialog` 模态进度框（`dlg.Show(); IsEnabled=false;`）——换成非模态的轻量进度（状态行/素材角标）。`ProxyDialog.xaml` 可删或只留作「手动重建」用。
2. **默认原画 = 不转码**：新装/升级后导入任何素材都不产生代理文件、不占 CPU 磁盘；只有用户在快捷栏/设置里选了某个代理预设，才对缺代理的视频按需生成。
3. **按需、按优先级排队**：选预设 P 时，为当前工程里（含素材箱、时间线引用到的）缺 P 代理的视频入队。后台队列并发 1（本机核不多，转码+软解互相抢），子进程 `BelowNormal` 优先级；优先当前播放头附近/时间线在用的素材，再排素材箱其余。
4. **播放时不抢资源**：默认「正在播放时暂停后台转码，暂停/空闲后再继续」，避免 User 选 720p 后一边原画播放一边转码把画面拖卡（可用 `PlaybackController.IsActive` 判断）。设置/提示里说明。
5. **跳过无意义的转码**（纯函数 `ProxyPolicy.NeedsProxy(asset, preset)`）：源本身就是 H.264 8-bit + 宽高 ≤ 预设按比例缩放后的尺寸 + fps ≤ 预设 fps（如 1080p30 H.264 素材选 1080p 预设）→ 不需要代理，标记为「直接用原素材」；HEVC / 10-bit / 比预设大 / 帧率更高 → 生成。跳过逻辑写单测。
6. **进度与取消**：状态行「正在生成 720p 代理 2/5 · 64%」；素材箱/时间线片段上小角标（生成中/已就绪/失败）；可取消当前与全部。失败不阻塞（`proxy-failed` 日志 + 提示，该素材继续原画）。
7. **改预设规格 → 旧代理作废**：文件名带规格（§2.2），新规格视为缺代理，选到就重建；旧文件进「清理未使用代理」。改名不重建。删除预设 → 其代理文件不再被引用，可在现场清理或由清理按钮回收。
8. **缓存管理**：设置页状态行显示 `Config\proxies` 占用与文件数；「打开代理文件夹」「清理未使用代理」；启动时可显示一行「代理缓存占用 X MB」不打扰。
9. **中断恢复**：转码写临时文件 `xxx.part.mp4`，完成才改名/登记（现有 `TranscodeAsync` 已是 tmp→Move 的思路）；应用退出取消子进程并清临时文件；下次选预设自动补生成。
10. **和 #2 的其余部分**：本方案解决导入阻塞与代理策略；「4K 原画首播顿挫」「疑似音画不同步」仍需在 #2 里继续做（泵的启动/预缓冲、追帧丢帧策略、评估硬解等），设计里不展开。

## 8. 文案 / i18n（三套语言一起改：zh-CN、zh-TC、en-US）

新增/替换（示意，实施时定稿）：

- `preview.source` = 预览来源；`preview.source.original` = 原画；`preview.source.tooltip`（说明）；`preview.source.originalHint` = 原画：直接解码原素材…
- `preview.quality` / `.auto` / `.high` / `.medium` / `.low`：删除（先确认没有别处引用/测试引用）。
- `settings.proxy.hint`：换成 §3 的新文案。
- `settings.proxy.add` = 新建预设（旧「添加为新预设」）；`settings.proxy.apply` / `.applied` 随保存按钮一起去掉；`settings.proxy.name` / `.size` / `.fps` 保留。
- 新：`settings.proxy.original`（原画行描述）、`settings.proxy.inUse`（使用中）、`settings.proxy.copy`（复制）、`settings.proxy.rename`、`settings.proxy.dup`（名称不能重复）、`settings.proxy.openFolder`（打开代理文件夹）、`settings.proxy.cleanup`（清理未使用代理）、`settings.proxy.cleanupDone`（已清理 {0} 个，释放 {1} MB）、`settings.proxy.usage`（已占用 {0} MB · {1} 个文件）、`settings.proxy.restoreDefaults`（恢复默认）、`settings.proxy.moved`、`settings.proxy.saved`、`preview.proxy.generating`（正在生成 {0} 代理… {1}%）、`preview.proxy.ready`、`preview.proxy.failed`、`preview.tip.stutter`（画面卡顿？试试切换到 {0} 代理）。
- `proxy.title` / `proxy.cancel` / `proxy.skipped` 保留（非模态进度与跳过日志用）。
- 项目有 i18n 完整性测试，三套 JSON 的键要同步增删。

## 9. 验收（实施后逐条做）

**单元测试（Core）**

1. `Preferences.Normalize` 迁移：`auto`→原画；`high`→1080p；`medium`→720p；`low`→540p；不存在的 Id→原画；旧 `ProxyPresetId` 字段的文件能迁。
2. 预设顺序 JSON 往返保持；`MovePreset(list, from, to)` 边界（头、尾、原位）正确。
3. `ProxyPolicy.NeedsProxy`：H.264 1080p30 + 1080p 预设 → 否；HEVC 4K + 720p → 是；源尺寸大于预设 → 是；fps 高于预设 → 是。
4. 代理文件名/规格键：改 w/h/fps 生成新键，改名键不变。
5. `PreviewSourceResolver`：原画路径；代理存在返回代理；代理缺失回退原画并带 NeedsBuild。
6. 现有 114 测试全绿 + 新增通过。

**GUI 手测（桌面安装版）**

1. 设置→通用：代理区是列表，单击某预设立刻「使用中」，无「保存修改」按钮；`preferences.json` 里 `PreviewSource` 马上变。
2. 新建预设 → 设置列表末尾、预览框下快捷选择器**同时**出现并选中它；不重启。
3. 拖动预设到第 1 位 → 松手后设置列表与快捷选择器顺序都变；重启后顺序保持；使用中的项不变；`Alt+↑/↓` 同样生效。
4. 改名 / 改尺寸：标签立刻更新；改尺寸后该预设代理标记重建（旧代理不复用）。
5. 删除在用的预设 → 两处都回「原画」；删到底只剩原画行也能用。
6. 快捷选择器选一个还没生成代理的预设 → 先显示原画 + 「正在生成 …%」；后台完成后自动换成代理；播放时切来源，画面比例与停播一致（I-121 回归：2580×1080 素材按播放不缩小）。
7. 新装/默认：打开工程原画被选中；导入 4K 素材**没有模态进度框**、立刻进时间线可剪；不选代理时 `Config\proxies` 不新增文件。
8. 播放中观察：选代理后若正在播放，后台转码暂停、暂停播放后继续（若采此策略）。
9. 清理未使用代理：旧版 `{assetId}.mp4`、已删预设的代理被清掉，占用数字下降，正在用的不动。
10. 三套语言切一遍无缺字/漏键；深色、浅色皮肤下列表与拖动指示可见。

## 10. 实施顺序（估）

1. **模型+纯逻辑+单测**：`Preferences` 新字段与迁移、事件；`Asset.Proxies`；`PreviewSourceResolver`、`ProxyPolicy`、文件名规格键；单测先行。
2. **设置页重做**：ListBox 即时点选、原画行、新建/复制/改名/改规格/删除、拖动排序、打开文件夹、清理、状态行；i18n。
3. **快捷栏与渲染切换**：快捷选择器重建与同步；`FrameService`/泵走解析器；`PausedPreviewSize`/`PumpSize` 按来源；I-121 回归。
4. **后台转码队列（#2 主体）**：导入去同步转码、非模态进度、按需入队、播放时暂停、跳过无意义转码、失败回退、取消与临时文件。
5. **收尾**：文档（issues I-120 实施记录、VERIFY、REPORT、HANDOFF、CHANGELOG、README 截图）、全量测试、打包、版本号按小修复/功能更新的规矩（功能级改动 → 正常升版本或按用户口径确认；小修 `-MMDDHHMM`）、Release、回 issue #2。

## 11. 可以再商量的点（默认已按下述做）

- 默认原画：已按用户指定。**只在选到代理预设时才生成**（默认原画下不偷跑转码）。
- 「自动」整个去掉，不一分为二保留「自动选档」。
- 代理设置留在「通用」页语言设置下方（同页同类控件），不单开一级分类。
- 播放时自动暂停后台转码、暂停后继续（避免抢 CPU）。
- 删除预设/清理代理不弹确认框，状态行给结果；原画行不可删。

## 12. 与其它文档的关系

- `issues.md` I-120（GitHub #2 的待办）：本方案落地后按阶段勾掉；I-121（播放画面瞬间缩小）的修法（泵出帧 = 内容比例、不加 pad）在 §5 保留为回归项。
- `docs\HANDOFF.md` §5 第一条已加本方案指针。
- 相关旧记录：`docs\VERIFY.md`（代理能力 T 项）、`docs\REPORT.md`、`CHANGELOG.md` v0.9.1 系列。

## 13. 实施记录（2026-12-28，Alpha_v0.9.2）

已落地（与上面的设计稿一致的部分）：

- `Preferences.PreviewSource`（`Preferences.OriginalSource` = `"original"`，默认）取代 `PreviewQuality`；旧值迁移 auto→原画、high/medium/low→1080p/720p/540p；`ProxyPresets` 列表顺序即设置页/快捷栏顺序；`MovePreset` 支持拖动排序。
- 新 `src\LiteCut.Core\Media\PreviewSourceResolver.cs`：`ProxyPolicy.NeedsProxy`（非 h264 / 非 8-bit 白名单像素格式 / fps 高于预设 / 超预设宽高 → 需要代理；其余直放）与 `PreviewSourceResolver.Resolve`（返回来源路径、是否代理、画布尺寸、是否需生成）。
- `ProxyService`：代理文件名 `{assetId}-{w}x{h}@{fps}.mp4`（`ProxyFileName/ProxyPathFor/SpecKey`）；`TranscodeAsync` 低优先级 + 可暂停（`NtSuspendProcess/NtResumeProcess`）；`GetDirectoryUsage/IsReferencedByPreset/CleanupUnused`。
- `SettingsWindow` 预览代理块重做为 ListBox（原画第一且不可删、点选即生效、新建/复制/改名/改规格/删除即时保存、鼠标拖动排序 + `Alt+↑/↓`、打开文件夹、清理未使用并显示占用）。
- `MainWindow`：`SourceCombo` = 原画 + 预设名（同一 `App.Prefs.ProxyPresets`，`App.PreviewSettingsChanged` 事件即时重建并刷新预览/队列）；`ProxyGenerationQueue`（`src\LiteCut.App\Media\ProxyQueue.cs`）后台单并发按需生成，按时间线剪辑离播放头由近到远排序，播放暂停、可取消、状态提示、失败回退原画、成功后写 `Asset.Proxies[presetId]` 并换源刷新。
- 停播帧/泵都按解析出来的来源与画布尺寸；`VideoPumpPolicy.BuildArgs` 去掉 `pad=`，改为等比 `scale`（I-121 的 `FitFrameSize` 修法保留）；`PausedPreviewSize` 与泵上限一致。
- `MediaProbe` 像素格式正则修复（两组括号的 h264 行也能解析）；`MediaTests` 增加 h264/yuv420p 断言；`PreviewSourceTests` 4 例（含真实 ffmpeg 端到端 2580×1080→1280×536）。

与设计稿的差异 / 未做：

- 设计稿里标「可取舍」的卡顿提示条（「画面卡顿？试试切到 720p 代理」）未做。
- 素材箱/时间线素材的「代理/原画」角标本轮未做（部分由快捷栏与状态栏提示替代）。
- 旧 `ProxyDialog.xaml/.cs` 保留在仓库但已无代码引用（未删）。
- GUI 手测（验收 10 条）未做：本会话 Computer Use 取用该应用超时未获授权（APP_ACCESS_TIMED_OUT），只完成单测 + 打包脚本真启动 + 开发版冒烟；待用户安装 `Alpha_v0.9.2` 后在真实窗口验收。
