# 人工验收步骤（v0.1 当前进度）

> 每一步都写明：操作 → 预期 → 怎么记录结果。用发布包走，不要用开发目录。
> 发布包：`dist\LiteCut-v0.2.0-win-x64-green.zip`，解压到任意目录（路径可含中文与空格），双击 `LiteCut.exe`。

## T1 冷启动 · 内存 · 语言 · 皮肤

1. 双击 `LiteCut.exe`。
   - 预期：主窗口出现，标题“LiteCut — 未命名”，素材箱空态文案可见，状态栏左侧“环境自检：正常”。
   - 记录：手机/系统截图；日志 `%LOCALAPPDATA%\LiteCut\logs\app-YYYYMMDD.log` 中 `startup.ms` 与 `startup-phases`。
2. 打开“设置…”，把语言切到 English，再切回中文。
   - 预期：菜单、状态栏、素材箱空态、设置页全部即时变化；不需要重启。
   - 记录：两张截图（en / zh），确认无残留中文或英文混排。
3. 在设置页“外观”里切 `light` 与 `midnight`，再切回 `dark-pro`。
   - 预期：窗口底色、面板、按钮强调色、时间轴轨道色即时变化；工程内容不丢。
   - 记录：三张截图。
4. 关闭设置页，任务管理器看进程内存。
   - 预期：WorkingSet < 300 MB（本机实测 148.6 MB）。

## T2 导入与素材箱

准备素材（任意来源，建议含）：
- 一个 2 s 左右的 MP4（视频+音频）；
- 一个 MP3；
- 一张 PNG；
- 一个 4K MP4；
- 一个把任意 txt 改名成 `.mp4` 的坏文件；
- 一个同名的重复文件（用于去重）；
- 一个不支持的后缀（如 `.txt`）。

1. “导入媒体…”多选上面全部文件 → 打开。
   - 预期：支持的素材逐条进入素材箱；坏文件也进箱但标红/显示“离线”与错误原因；`.txt` 被跳过并弹提示；重复路径被跳过并提示。
   - 记录：素材箱截图 + 日志 `import-asset` / `import-skipped` / `import-corrupt`。
2. 直接从资源管理器把一批文件拖进窗口。
   - 预期：与“导入媒体”一致；窗口有“可放置”光标。
3. 双击一个素材行。
   - 预期：v0.1 当前仅提示“预览在 M4 提供”（无崩溃）。
4. 右键素材行 → “在资源管理器中显示”。
   - 预期：资源管理器打开并选中该文件。
5. 选中一个素材按 Delete → 确认。
   - 预期：素材行消失，工程内对应素材被移除；再保存、重开工程不复活。
6. “文件 → 保存工程为…”选一个中文+空格路径 → 保存；关闭程序；双击该 `.lcproj` 重新打开。
   - 预期：素材箱内容、名称、时长、分辨率与保存前一致；坏文件仍显示离线。
   - 记录：工程 JSON（可截取前 30 行）与重开截图。
7. 把工程文件对应的一个素材在磁盘上改名/删除，再打开工程。
   - 预期：该素材标“离线”，其余正常；日志有 `project-load` 警告。
8. 用文本编辑器把 `.lcproj` 改成非法 JSON，再打开。
   - 预期：人话错误弹窗（“工程文件损坏或版本不支持”+ 路径），程序不崩。

## T3 语言/皮肤扩展包

1. 在 `LiteCut.exe` 同目录新建 `lang\ja-JP.json`，内容按 SPEC 附录 D 的最小样例（至少 `schema/version/locale/nativeName/fallback/strings`）。
   - 预期：设置页语言下拉出现 `日本語`（外部包带 `*`），不重启可切；切到它后缺的键回退英文。
2. 把 `locale` 改成与文件名不一致，刷新语言列表。
   - 预期：该包被跳过，设置页显示问题原因；内置两语言不受影响。
3. 在 `skins\` 放一个 `ocean.json`（`id=ocean`、`basedOn=dark`、`tokens.accent="#2aa9ff"`）。
   - 预期：设置页外观下拉出现“海蓝”；切换后强调色变化，重启后保持。
4. 删除 `skins\ocean.json` 后重启。
   - 预期：回退 `dark-pro`，设置页不再列出它；无崩溃。

## 记录格式

每条结果写：`T2-3 通过 / 失败（现象） / 证据路径`，追加到 `issues.md` 对应条目下。

## T4 时间轴编辑（M3）

1. 双击素材箱里的 `clip 测试.mp4`（右侧时间轴上播放头在 0）。
   - 预期：V1 轨出现一段剪辑，标题“1 段剪辑 · 总长 00:00:02”，预览占位文案消失。
   - 证据：`.out\evidence\timeline-inserted.png`。
2. 单击该剪辑（选中蓝框），横向拖动约 1 秒；再拖到 V2 轨落点。
   - 预期：起点/总长随之变长或变化；换轨后仍在 V2；Ctrl+Z 逐步回退，重做可恢复。
3. 把鼠标移到剪辑右边缘（±6 px 出现横向光标），左键拖短。
   - 预期：时长缩短；再拖左边缘向内，工程保存后 `sourceInUs > 0`（左修剪吃素材头）。
4. 在剪辑内点标尺把播放头放进去，按 Ctrl+K 或“剪辑 → 在播放头处分割”。
   - 预期：变成两段，时间轴标题计数加 1；Ctrl+Z 撤销回一段。
   - 证据：`.out\evidence\timeline-split.png`、`timeline-undo.png`。
5. 选中一段，按 S 或“剪辑 → 静音”。
   - 预期：该剪辑底部出现“静音”标记；再按一次取消；音频轨头 M 键效果相同（轨道级）。
   - 若失败：记录现象到 I-15。
6. 选中一段按 Delete。
   - 预期：删除；撤销可恢复。
7. 选中视频剪辑，“剪辑 → 移动到轨道 → A1”。
   - 预期：拒绝换轨并提示“轨道类型不匹配”；仍留在原轨。
8. 把鼠标放到空白处左键拖出一个框，套住两段。
   - 预期：两段同时选中（Ctrl 加选/减选）；拖动任一段整体移动，一次 Ctrl+Z 全部回退。
9. 双击音频素材插入音轨，看剪辑底部波形；用“序列 → 显示波形”关掉再打开。
   - 预期：波形与素材包络一致（夹具是恒定正弦音，呈等高密线块属正常；换强弱变化的录音可见起伏）；开关即时生效。
   - 证据：`.out\evidence\m5-waveform.png`。
10. 选中带声音的视频剪辑，按 Ctrl+Shift+D（或“剪辑 → 音频分离”）。
   - 预期：生成独立音频剪辑并落到同序号音轨（V2→A2），视频保留画面；一次 Ctrl+Z 同时撤销两边。
   - 证据：`.out\evidence\m5-detached.png`。
11. 播放该段并戴耳机听。
   - 预期：只有分离出来的音轨出声，原视频不再叠加第二份声音（分离后 `audioDetached=true`）。
12. 选中音频剪辑，在属性面板把音量拖到 -12 dB，再勾选“静音”，保存工程。
12b. 工具栏直接操作（I-28）：在时间轴把播放头放到 0，点“入点”；再把播放头放到 1 秒，点“出点”。`
    - 预期：标尺出现 I/O 两条虚线标记并高亮入出点区间；“剪辑”菜单里“清除入点/出点/入出点”变为可用；保存后 `sequence.inPointUs/outPointUs` 有值。`
    - 再点“分割/删除/撤销/重做/分离音频/静音”，行为与菜单一致（同一套置灰条件）。`
   - 预期：面板数值与滑块即时变化；保存后 JSON 里 `volumeDb=-12`、`muted=true`；重新打开仍是该值；播放该段无声。
   - 证据：`.out\evidence\m5-properties.png`。
13. 最大化窗口，暂停在任意视频帧看预览。
    - 预期：画面按面板物理像素抽取（暂停 ≤1920×1080、播放中 ≤1280×720），细节清晰、无放大发虚；拖动播放头仍按 ≤15 fps 刷新。
    - 证据：`.out\evidence\m8-preview-max.png`。
14. 选中带声视频/音频剪辑，在属性面板解除“静音”，按空格播放。
    - 预期：**能听到声音**；状态栏无音频错误；日志 `playback-start` 的 `audio` 为 `mix`、`started:true`，`playback-stop` 的 `peak>0`、`audioPosUs` 随播放增长、`audioErr` 为空。
    - 证据：`.out\evidence\audio-playback-peak.log`。
15. 用含空格和中文路径的素材（夹具 `测试 素材\clip 测试.mp4`）重放第 13–14 步。
    - 预期：画面与声音都正常，不再出现 `Error opening input file`。
16. 勾选“静音”后播放并导出 MP4。
    - 预期：播放无声；导出文件无音轨（`ffprobe -show_streams` 只有视频流），日志 `audio:"none"`。

## T5 播放与预览（M4）

1. 打开 `.tmp\fixtures\fixture-lcproj.lcproj`，点标尺把播放头放到 2 s。
   - 预期：预览显示彩条帧（画面烧录时间码与源位置一致），预览时间码 `00:00:02:xx`。
   - 证据：`.out\evidence\preview-frame.png`。
2. 按空格或点 `▶`。
   - 预期：按钮变 `⏸`、状态变「播放中」，播放头连续前进；到序列末尾变成「已到结尾」；再按空格暂停。
   - 证据：`.out\evidence\m4-playing.png`、`playback-ended.png`。
3. 按 Home / End，再按几次 `←` / `→`。
   - 预期：跳到开头/末尾；每按一次 `→` 前进一帧（30 fps 下一格 1/30 s），`Shift+→` 前进 5 帧；时间码同步。
   - 证据：`.out\evidence\frame-step.png`。
4. 双击素材箱 `纯音频 测试.mp3` 插入 A1，空格播放，戴耳机。
   - 预期：能听到测试音；音画基本同步（人工判断误差 ≤1 帧）；日志出现 `playback-start ... audio=mix started=true`。
   - 证据：`.out\evidence\audio-inserted.png`。
5. 选中该音频按 S（或「剪辑 → 静音」）后再播放。
   - 预期：该段无声、底部出现「静音」标记；再按 S 取消静音后恢复出声。
6. 把播放头放到两段剪辑之间的空隙再播放。
   - 预期：画面全黑并显示「此处为黑场（时间轴空隙）」，时间码继续走、不冻结、不报错。
7. 双击图片素材 `静帧 测试.png` 插入，移动播放头穿过它。
   - 预期：预览显示静帧，不闪烁黑屏。
8. 关掉 ffmpeg（改名为 `tools\ffmpeg\ffmpeg.exe.bak`）重开工程。
   - 预期：预览显示取帧失败提示、日志记录 error、程序不崩溃；恢复文件名后重试正常。
   - 视为通过的标准：以上 8 条全过；第 4 条必须真的听到声音。
## T6 导出（M6，人工验收）

1. 打开 `fixture-lcproj`，文件 → 导出媒体（Ctrl+M）。
   - 预期：对话框出现，预设默认「MP4 · H.264 1080p」，输出路径默认到「视频」目录、文件名=工程名.mp4，参数 1920×1080 / 30 fps / 质量 CRF 20 / 音频 192 kbps。证据：`.out\evidence\m6-export-dialog.png`。
2. 直接点「开始导出」。
   - 预期：进度条推进、按钮禁用；完成后显示「已导出：<路径>」；用 ffprobe 校验为 h264 1920×1080 30 fps，且因 A2 静音而无音轨。证据：`.out\evidence\m6-export-success.png`。
3. 依次切换 12 个预设各导一次（含 MKV / WebM VP9 / MOV ProRes / mp3 / flac / wav / m4a / JPG / PNG / GIF），每次 ffprobe 校验容器与编码器。
   - 自动化：`dotnet run --project tests\LiteCut.Tests -c Release -- export` 里的“真实 ffmpeg 跑通附录 C 全部 12 个预设”。
4. 把分辨率改成 1280×720、帧率 25、CRF 20 后再导。
   - 预期：ffprobe 显示 `1280x720` 与 `25/1`；越界值（如 0 宽、999 fps）被夹取并在参数区标黄。
5. 选 WebM VP9 导出，进度到约 30% 时点「取消」。
   - 预期：显示「已取消：临时文件与半成品已清理」，输出目录没有该文件，`%LOCALAPPDATA%\LiteCut\temp` 下无残留任务目录。
6. 退出 LiteCut，把 `tools\ffmpeg\ffmpeg.exe` 改名为 `.bak`，重开并导出。
   - 预期：显示「找不到 ffmpeg：<路径>。请把 ffmpeg.exe 放回 tools\ffmpeg 后重试。」程序不崩溃、不留半成品；证据：`.out\evidence\m6-export-failed.png`。恢复文件名后重试成功。
7. 设入点/出点（I / O）后导出，范围选「入点到出点」。
   - 预期：输出时长等于出点−入点；范围选「整条序列」时忽略入出点。
   - 视为通过的标准：1–2、4–7 全过；第 3 条由自动化真实导出兜底。

## T7 资源管理器右键入口 + 全界面语言完整（M7）

前置：绿色包已解压；不要求管理员。

1. 打开「设置 → 通用」，点「注册右键菜单」。
   - 预期：状态显示「状态：已注册」；`reg query "HKCU\Software\Classes\*\shell\LiteCut" /s` 能看到 `(Default)`、`Icon`、`MultiSelectModel`、`command`。
   - 证据：`.out\evidence\m7-shell-registered.png`。
2. 关掉 LiteCut，在资源管理器里右键一个 mp4 / png / mp3。
   - 预期：右键菜单出现「用 LiteCut 打开」。
3. 点它。
   - 预期：LiteCut 启动且素材只出现一次；标题带 `*`（未保存），状态栏提示导入数量。
   - 自动化等价：`LiteCut.exe "…\静帧 测试.png"` 已实测能导入并标记未保存。
4. 回到「设置 → 通用」点「取消注册」，再右键文件。
   - 预期：菜单项消失；`reg query` 返回「找不到」。
5. 语言：切到 English。
   - 预期：菜单栏、工具栏、面板标题、空状态提示、时间轴轨道名（Video Track / Audio Track）、状态栏（Ready）、设置窗口标题与全部设置项、对话框按钮全部立即变英文，无需重启。
   - 证据：`.out\evidence\m7-ui-en.png`、`m7-settings-en.png`。
6. 切回简体中文。
   - 预期：全部立即回中文（就绪 / 视频轨 / 音频轨 / 设置）。
   - 证据：`.out\evidence\m7-ui-zh.png`、`m7-settings-zh.png`。
   - 视为通过的标准：1–6 全过；第 2–3 条若 Explorer 缓存未刷新，注销重登或重启资源管理器后再试。

13. 复制 / 剪切 / 粘贴（M8 补齐）：选中一条剪辑按 Ctrl+C，把播放头移到 3 秒处按 Ctrl+V；再按 Ctrl+X 后 Ctrl+Z。
   - 预期：粘贴生成新剪辑并落在播放头（相对位置保持），状态栏「已粘贴 N 条剪辑」；剪切后轨道空出，Ctrl+Z 一次恢复同一条剪辑（同 id）。
   - 自动化：`dotnet run --project tests\LiteCut.Tests -c Release -- 剪贴板`。

### T8 v0.2 UI 批（人工 10 分钟）

| # | 操作 | 预期 |
|---|---|---|
| 1 | 从素材箱把一段视频拖到 V1 | 出现剪辑，且随鼠标位置落点 |
| 2 | 把素材拖到 A2 下方空白处 | 自动新增一条同类轨道，剪辑落在新轨 |
| 3 | 右键轨道上的剪辑 | 菜单在鼠标处弹出，深色底、文字完整 |
| 4 | 选中剪辑看属性面板 | 音量滑块有刻度，左右范围对称 |
| 5 | 拖音量滑块到最左/最右 | 显示 -24 dB / +24 dB |
| 6 | 预览右下角切「低/中/高/自动」 | 画面清晰度变化；重开程序保持 |
| 7 | 把播放头放到两段素材之间 | 预览纯黑，无“此处为黑场”文字 |
| 8 | 设置→外观，切到「浅色」 | 主窗口、时间轴一起变浅；切回深色同样 |
| 9 | 设置→环境，查看日志目录 | 默认 `<安装目录>\logs`；改到别处后重启生效 |
| 10 | 时间轴标题栏图标按钮 | 撤销/重做/分割/删除/入点/出点/分离/静音均可用且置灰规则正常 |

## T9 时间轴交互（v0.3 反馈批）

前置：打开 fixture 工程（含 1 个视频剪辑、1 段音频）。

1. **播放流畅度**：把播放头放在视频剪辑内按空格。预期：预览约 30fps 连续变化、无明显卡顿；再打开“设置→预览画质”为“高”重复，帧率仍应接近 30。
2. **资源管理器拖入**：从资源管理器把 `clip 测试.mp4` 拖到时间轴 V1 空白处。预期：素材自动进素材箱，并在落点生成剪辑；状态栏“已插入 1 段剪辑”。
3. **右键打开进已开工程**：先保持 LiteCut 打开，在资源管理器右键某素材选“用 LiteCut 打开”。预期：不新开进程；素材进入当前工程素材箱；若一次打开多个，弹出询问（是=插入时间轴，否=素材箱）。
4. **边缘拖动与吸附**：拖动剪辑右边缘改变时长；靠近另一剪辑首/尾或播放头时自动贴合（容差约 12 px）；按住 Alt 拖动可临时关闭吸附。
5. **图层边界**：把窗口缩到最小、上下滚动时间轴。预期：剪辑不会画到预览/属性/状态栏上。
6. **设置入口**：文件菜单里能看到“设置…”；工具条不再有独立“设置…”按钮。
7. **滚动与缩放**：时间轴下方出现水平滚动条；点标题行“－/＋”能缩放；滚动条拖动时标尺与剪辑同步移动。
8. **添加轨道**：点“V+”“A+”各一次。预期：轨道数增加、标尺下移、状态栏提示“已新增轨道”；最多 8 轨。
9. **分离按钮**：悬停“分离”按钮应显示“分离音频”；点击后音频落到同序号音轨，原视频不再出声。

## T10 v0.4 界面/代理/图标回归（2026-12-14）

| 步骤 | 用户动作 | 预期结果 |
|---|---|---|
| ① | 启动程序，观察时间轴最下方 | 细滚动条（8px）位于时间轴网格底部，不与轨道行重叠；标题行“－/＋”可缩放 |
| ② | 导入 测试\C0135.MP4（411 MB 4K） | 出现“正在生成预览代理（960×540）”进度窗并走到 100%；%LOCALAPPDATA%\LiteCut\proxies\ast_*.mp4 生成 960×540 文件；双击素材进时间轴，空格播放 2 秒画面流畅、预览清晰；保存工程后 JSON 的 asset 含 proxyPath |
| ③ | 点击时间轴标题行 V+ / A+；从资源管理器拖视频到时间轴空白处/轨道下方 | 分别新增视频/音频轨（编号递增，上限 8）；拖入素材在落点插入剪辑（无同类型轨则新建） |
| ④ | 选中带声音的视频剪辑 → Ctrl+Shift+D；鼠标悬停剪刀/垃圾桶/♪/V+ 等按钮 | 音频落到同序号音轨，原视频属性面板“静音”✓；悬停显示深色提示框且文字完整（无白框空字）；删除按钮为垃圾桶图标 |
| ⑤ | 点击视频轨 V 按钮 | V 按钮变红底表示该轨被静音，预览画面跳过该轨（显示下层/黑场） |
| ⑥ | 查看窗口标题栏与任务栏图标 | 标题栏为深色（与主界面同风格），含程序图标与 —/□/✕；任务栏/窗口图标为 图标\ 中的新图标 |
## T11 v0.2 编辑内核（A8/A1/A2，2026-12-14）

前置：打开任意工程，V1 上有两段带间隔的剪辑；素材时长足够（如 `测试\C0128.MP4`，10 s）。

| 步骤 | 操作 | 预期 |
|---|---|---|
| ① 插入粘贴 | 选中一段剪辑 Ctrl+C，把播放头放到另一段剪辑中间，按 Ctrl+Shift+V | 落点处切开原剪辑，右侧连同下游整体后移；状态栏“已插入粘贴 N 条剪辑”；Ctrl+Z 一次完全恢复 |
| ② 插入末尾 | 播放头放在剪辑末尾或空白处，Ctrl+Shift+V | 不切开任何剪辑，只在落点插入 |
| ③ 波纹删除 | 选中 V1 上中间一段（后段与前段之间有间隙），按 Shift+Delete | 同轨后面的剪辑整体左移填满空隙，后段时长与源位置不变；状态栏“已波纹删除 1 条剪辑”；Ctrl+Z 恢复；V2/A1 不动 |
| ④ 波纹删除右键 | 右键剪辑 → “波纹删除” | 同 ③ |
| ⑤ 多选波纹删除 | 框选同轨两段（不相邻）按 Shift+Delete | 两段都移除，其后的剪辑左移两段时长之和；一次 Ctrl+Z 全部恢复 |
| ⑥ 拖动撤销粒度 | 拖动一段剪辑（左右移动几次）松手后 Ctrl+Z | 一次撤销回到拖动前位置，而不是回到移动中途 |

自动化对应：`edit: 拖动中 60 次编辑只留一个撤销步`、`edit: 可嵌套事务只产生一个撤销步`、`edit: 插入放置把下游后移并切开跨越剪辑`、`edit: 插入点在剪辑末尾时不切开`、`edit: 视频剪辑不能插入音频轨`、`剪贴板：插入粘贴后移下游`、`edit: 波纹删除让同轨下游左移填满空隙`、`edit: 多选波纹删除从右往左处理`、`edit: 波纹删除不动其他轨`（全量 67/67）。
T10-③ 真机已验（2026-12-14）：资源管理器拖 `测试\C0128.MP4` 到 V1，证据 `.out\evidence\i58-explorer-drop-timeline.png`。

## T12 v0.2.1 播放预览修复（2026-12-14）

前置：素材 `测试\C0131.MP4`（4K，10 s，带声音）或任意带声音视频；导入并放到 V1。

| 步骤 | 操作 | 预期 |
|---|---|---|
| ① 播放 | 播放头放到 0，按空格/播放 | 约 0.1–0.2 s 内预览出现画面并随播放连续变化（约 30 fps），不再只有声音；时间轴播放头同步推进 |
| ② 暂停/继续 | 播放约 2 秒后暂停，再按播放 | 画面停在当前位置；继续播放从该位置恢复，不黑屏、不卡住 |
| ③ 中段起播 | 把播放头放到 1 秒以后（或剪辑中段）再播放 | 预览从该位置立即起播（不再等待与偏移等长的黑屏时间） |
| ④ 跨剪辑 | V1 上放两段不同素材连续播放 | 到第二段边界后预览切到第二段画面 |
| ⑤ 画质档位 | 播放中在预览右下角切换 高/中/低/自动 | 画面继续播放（重起帧泵后恢复），不卡死 |
| ⑥ 静帧/图片与纯音频 | 播放纯音频素材或图片剪辑 | 纯音频时预览保持黑/静态；图片正常显示；不崩溃 |

自动化对应：`playback: 帧泵参数不含 -re 且按源位置 seek（I-70 回归）`、`playback: 帧泵按帧号节拍推帧，落后 1.5 帧丢弃追实时`、`compose: 图片剪辑可被画面命中（I-71）`（全量 70/70）。

T12 真机已验（2026-12-14，v0.2.1）：① 播放 0.4 s 与 1.4 s 预览为不同帧、时间码推进；② 暂停帧停在 0:00:01:21（日志 `playback-stop` atUs 1.708 s），继续从 3.12 s 起播画面正常；③ 从 6.3 s 中段起播，0.35 s 截图已有画面；④ 播放跨 10.56 s 剪辑边界后切到第二段 test pattern（0:00:11:20）；⑤ 播放中切 中(720p)/高(1080p) 重起帧泵（854×480、1280×720）后继续播放；⑥ 图片剪辑暂停与播放均显示图片（修复 I-71），纯音频正常。证据 `.out\evidence\i70-*.png`、`.out\evidence\i71-image-preview.png`。

## T13 Alpha_v0.1.0 音量滑条与安装程序（2026-12-15）

前置：任意带声音的视频放到 V1，选中该剪辑。

| 步骤 | 操作 | 预期 |
|---|---|---|
| ① 范围与标识 | 看属性面板音量滑条 | 滑条上方参考刻度线保留，两端标 `-100` 与 `+100`；右侧显示当前 dB（如 `0 dB`） |
| ② 拖动全程 | 按住滑块从中间拖到最右，再拖到最左 | 数值到 +100 dB / -100 dB，滑块跟随鼠标全程移动，不是一次只挪一小格 |
| ③ 0.5 dB 小格 | 拖到任意位置或轻移 1–2 px，看右侧读数 | 数值按 0.5 dB 取值（如 `-0.5 dB`、`+1.5 dB`） |
| ④ 撤销 | 一次拖动松手后 Ctrl+Z | 一次撤销回到拖动前音量 |
| ⑤ 一致性 | 把音量设到 ±100 后播放/导出 | 混音和导出使用同一 ±100 范围，不崩溃 |

自动化对应：`edit: 音量夹在 ±100、按 0.5 dB 步进，拖动只记一次撤销`、`model: 归一化音量保留 ±100 与 0.5 dB 步进`（全量 71/71）。

T13 真机已验（2026-12-15，用户授权只验证音量滑条）：UIA 读取滑条 `min=-100 max=100 small=0.5`；拖动 Thumb 到右端值 100（显示 +100 dB）、左端 -100（显示 -100 dB）、中间 -0.5、微移 2 px → 1.5；证据 `.out\evidence\alpha-volume-100.png`、`alpha-volume-minus100.png`、`alpha-volume-0.5step.png`。

### T13b 安装程序（未在本机运行验证）

产物 `dist\LiteCut-Alpha_v0.1.0-win-x64-setup.exe`（NSIS 3.05，66.4 MB）。人工验收：双击安装 → 默认装到 `%LOCALAPPDATA%\Programs\LiteCut` → 桌面/开始菜单快捷方式可启动 → 设置/应用列表可见 `LiteCut Alpha_v0.1.0` → 卸载后程序目录、快捷方式、HKCU 卸载项被清理。

## T14 Alpha_v0.1.1 音量键/滚轮、预览代理与界面统一（2026-12-15）

前置：一个带声音的视频放到 V1 并选中；另建一个空工程用于导入测试。

| 步骤 | 操作 | 预期 |
|---|---|---|
| ① 音量键盘左右 | 选中剪辑，点一下音量滑条后按 ← 和 → | 每次 ±0.5 dB（如 0 → +0.5 → +1.0）；按 ↑/↓ 音量不变、时间轴也不逐帧走 |
| ② 音量滚轮 | 鼠标移到音量滑条上滚一格 / 往下滚一格 | 每次 +0.5 / -0.5 dB，读数与滑块同步 |
| ③ 预览画质下拉 | 在预览框下画质下拉框的左、中、右各点一次 | 每次都能展开预设列表（不是只有右侧箭头能点） |
| ④ 预览代理默认 | 设置 → 通用 → 预览代理 | 默认 1920 × 1080、30 fps；改值点“应用”后写入 `%LOCALAPPDATA%\LiteCut\preferences.json` 的 `proxyWidth/proxyHeight/proxyFps`；越界/非法值给出提示不保存 |
| ⑤ 代理生效 | 新建工程导入一个 4K 视频 | 日志 `proxy-start width=1920 height=1080 fps=30`（或设置里的值），生成的代理为 h264 1920×1080 30 fps |
| ⑥ 标题栏统一 | 打开“设置…”和“导出媒体…”窗口 | 顶部是图标 + 标题 + 最小化/最大化/关闭，与主窗口同款；可拖动标题栏、可调大小、按钮可用 |
| ⑦ 皮肤名 | 设置 → 外观 | 列表显示“深色”“浅色”，不再出现“·PR” |

自动化对应：`prefs: 预览代理默认 1920×1080@30，越界回默认、奇数取偶`、`playback: 代理默认 1080p30，支持自定义尺寸/帧率`、`skin:` 断言深色名称为“深色”、`edit: 音量夹在 ±100、按 0.5 dB 步进，拖动只记一次撤销`（含 `ClipVolume.Step`）；全量 73/73。

T14 真机已验（2026-12-15，用户授权复验 + 打包）：滑条 `min=-100 max=100 small=0.5`，聚焦后 →→← 值 0 → 0.5 → 1 → 0.5，↑↓ 保持 0.5，时间码不变；滚轮 +2/-1 值 0.5 → 1 → 1.5 → 1；画质下拉 92×24 在宽 10% / 50% / 95% 各点一次均展开；设置通用页三个数值框默认 1920/1080/30，改 1280/720/25 应用写盘、再改回 1920/1080/30 应用恢复；新导入 3840×2160 `4k 测试.mp4` 日志 `proxy-start width=1920 height=1080 fps=30` → `proxy-done ast_719177b8 bytes=123100`，`ffmpeg -i` 代理为 h264 yuv420p 1920×1080 30 fps；设置/导出窗口顶部均为同款标题栏（—/□/✕ 按钮存在）；外观页显示“深色”“浅色”。证据 `.out\evidence\alpha11-volume.png`、`alpha11-quality-combo.png`、`alpha11-settings.png`、`alpha11-skin.png`、`alpha11-proxy-settings.png`、`alpha11-export.png`、`alpha11-import-proxy1080p30.png`。注：随包只有 ffmpeg.exe 无 ffprobe.exe（自检 `ffprobe:false` 正常），查代理用 `ffmpeg -i`。

### T13c 安装程序（Alpha_v0.1.1）

产物 `dist\LiteCut-Alpha_v0.1.1-win-x64-setup.exe`（NSIS 3.05，66.4 MB，未在本机运行安装/卸载验证）。人工验收同 T13b，应用显示名 `LiteCut Alpha_v0.1.1`。

### T15 时间轴纵向滚动 / 缩放联动 / 画面变换 / 文字（Alpha_v0.2.0）

T15 真机已验（2026-12-16，用户授权自动操作与截图；程序取 `.tmp\publish\LiteCut.exe`，工程 `.tmp\fixtures\i70-playback-long.lcproj`）：

1. 点工具栏 `V+` 加到上限 8 条轨：时间轴最右侧出现纵向滚动条（UIA `TimelineVScroll` 17×247，max 243、large 200.7）；Value 设 243 滚到底，可见底部 V1/V2/A1/A2，顶部轨道被固定标尺裁掉一截；`TimelineScroll` 仍为 1256×17。
2. 鼠标指针在轨道区滚轮向下 2 格：`TimelineVScroll` 0 → 116（2×58 px）；Shift+滚轮横向滚动、Ctrl+滚轮以鼠标为锚缩放（原有）；滚到顶/底后该方向不再移动。
3. 缩放联动：按“＋”3 次后 `TimelineScroll.Maximum` 6453 → 12603.5；Value=Maximum/3=4201 时时间轴显示 0:25..0:30，横向滑块随缩放变短（`ViewportSize` 固定、`TotalScrollWidthPx = (SequenceEndUs+60s)/1e6 × pxPerSec`）。证据 `.tmp\alpha20-verify\vscroll-end.png`、`scroll-final.png`。
4. 点工具栏 `T`：V2 在播放头处出现 5 s 的“文字”剪辑，预览出现白色“文字”与 8 个缩放手柄 + 顶部旋转手柄；鼠标拖文字（窗口内 636,286 → 716,246）：属性“变换” X 960→1221.82、Y 540→386.18，状态栏“已调整变换”（`.tmp\alpha20-verify\text-dragged.png`）。
5. 属性“文字”区：内容 → `LiteCut 字幕`、字体 Microsoft YaHei UI、字号 96、填充 #FF00E5FF、描边 #FF202020 宽 4、背景 #AA000000、阴影 #99000000 (3/3)、加粗均生效；预览立即重绘（`.tmp\alpha20-verify\text-props-applied.png`）。
6. 导出（640×360）：12.57 s MP4（`.tmp\alpha20-verify\text-export.mp4`）；抽帧 1.0 s（`text-export-frame.png`）可见青色“LiteCut 字幕”带描边/背景/阴影叠在视频上；日志 `export-done`。

以下需人工复核（本次未逐项真机验收）：拖角/拖边缩放与旋转手柄的连续拖动手感；文字属性（行距/对齐/描边/背景/阴影开关）逐项的视觉效果；文字/图片/视频多层叠加的 z 序与不透明度；纯文字/文字+图片/文字+纯音频工程导出；播放中带文字工程的预览刷新；Ctrl+Z 一步回退变换；轨道拖到最底再删除轨道后的滚动条自动隐藏；导出文字层临时 PNG 目录清理。

自动化（79/79）覆盖：新增文字剪辑放最上层视频轨；文字/变换修改可撤销并受范围约束；复制选中剪辑落在原剪辑之后；文字层用 PNG 循环输入并给出缺失警告；图片/视频 Transform 生成缩放/透明度/旋转滤镜；离线素材不参与合成；文字层在最上、可见层按轨倒序返回。

## T16  Alpha_v0.2.1 体验反馈 14 条真机复验（2026-12-19）

环境：`.tmp\publish\LiteCut.exe`（发布前 `dotnet publish` 自包含构建，版本 0.2.1 / Alpha_v0.2.1），窗口 1280×820；脚本 `.tmp\alpha21-verify\ui.ps1`（UIA + SetCursorPos/mouse_event）；截图在 `.tmp\alpha21-verify\`。

1. 轨道头：V1/V2/A1/A2 右侧均有垃圾桶（`headers-crop.png`）；鼠标移到 V2 垃圾桶出现淡红框（`hover-delete.png`）；点 V2 垃圾桶，轨道被删且只剩 V1/A1/A2（`track-deleted.png`）；再点 `V+` 新增的一条在最上方，标号 V2（`track-added.png`）——与原有“新轨加在最上、Index=同类最大+1”一致。
2. 设置→通用→预览代理：下拉 `1080p · 1920×1080 @ 30 fps`、名称/宽/高/帧率框、`保存修改`/`添加为新预设`/`删除预设`。改名称“测试代理”、1280×720、25 → 添加成功（`settings-proxy-added.png`）；改帧率 24 → 保存修改（`settings-proxy-modified.png`）→ 删除（`settings-proxy-deleted.png`，回到 1080p）。
3. 设置→外观：皮肤列表 8 项（深色/浅色 + 6 套新配色）+ 打开皮肤文件夹按钮（`settings-appearance.png`）；切“机架灰·电光蓝”后主界面底色/强调色即时变化，状态栏“皮肤已切换：机架灰 · 电光蓝”（`skin-steel.png`）；切“浅色”，背景为柔和灰白非纯白（`settings-light.png`）。
4. 设置→通用→语言：列表含“繁體中文”；选中后设置页全繁体（`settings-zhTW.png`）；切回简体正常。语言页有“打开语言文件夹”按钮。
5. 新建空白工程，导入 2520×1080@24fps 的 21:9 测试片 `wide21x9_24fps.mp4`（ffmpeg testsrc2 生成，3.36 MB）：日志 `sequence-adapted size 2520x1080 fps 24000/1000`，状态栏“已导入 1 项 · 序列已匹配素材 2520×1080 @ 24 fps”（`wide-imported.png`）；拖入 V1 后点标尺到 0:16:14，预览整幅 21:9 填充宽度、上下非有效区为面板底色（`wide-dropped.png`、`wide-preview.png`）；同次日志 `proxy-start width=1920 height=1080 fps=30`。
6. 16:9 工程 `i70-playback-long.lcproj`：预览框 2.01:1 中两侧留白像素采样 `#252526`（=dark-pro PanelBg，不再是纯黑）。
7. 在 21:9 工程播放头处点 `T` 新建文字（默认 72 → 改字号 240）；在预览上拖动文字到左边缘附近：X 1260 → 240（文字包围盒宽 480 的一半 → 左边缘贴齐有效区左缘 0），Y 保持 540，缩放保持 100（`snap-left4.png`）——吸附生效。过程中曾拖到角手柄把 ScaleY 改小（`snap-left2.png` 42.93%），`重置变换` 可恢复。
8. 复验后无残留 LiteCut 进程；预设在测试后已删除（恢复为 1080p），皮肤/语言恢复深色/简体中文。
9. 待人工复核：皮肤 6 套的细节观感（用户已手动切换体验）；`默认/素材规格` 导出下拉在真机 ExportWindow 的显示（自动化已测 Build 输出）；21:9 导出实际片（自动化 13 预设含默认档真实 ffmpeg 通过）；编辑点 `.`/`,` 真机按键（自动化测 EditPoints 算法；键盘路径沿用同一快捷键处理器）。

自动化：`dotnet build LiteCut.slnx -c Release` 0 警告 0 错误；`dotnet run --project tests\LiteCut.Tests\LiteCut.Tests.csproj -c Release --no-build` → **87/87 通过**（3.6 s）。
## T17  Alpha_v0.2.1a 小版本复验（2026-12-19）

环境：`.tmp\publish\LiteCut.exe`（publish 自包含，ProductVersion Alpha_v0.2.1a / FileVersion 0.2.1.1），`dotnet build` 0 警告 0 错误，测试 90/90（3.3 s）；启动参数 `.tmp\fixtures\i70-playback-long.lcproj`。

1. 发布目录结构：仅 `Config/ lang/ skins/ tools/ zh-Hans/`（+根目录 exe/dll）；`lang` 有 en-US.json / zh-CN.json / zh-TC.json；`skins` 有 8 个 `<id>.json`；zip 根内同样含 `lang/`、`skins/` 且无 `Config/` 条目。
2. 首次运行（make-package 的测量启动）：`.tmp\publish\Config` 自动生成，含 `preferences.json`（952 B，来自旧 `%LOCALAPPDATA%\LiteCut` 的复制）、`logs/`、`cache/`（0.3 MB）、`proxies/`（31.4 MB）、`temp/`；启动日志 `app-paths` 记 `userDir=I:\software\LiteCut\.tmp\publish\Config`、`languageDir=...\lang`、`skinDir=...\skins`；旧 `C:\Users\Administrator\AppData\Local\LiteCut\preferences.json` 仍在（非破坏迁移）。
3. 设置→通用：语言列表顺序为 简体中文、繁體中文、English（简繁相邻），三项都不带 `*`（视为内置）；UIA `LanguageList` 文本 `简体中文 (zh-CN) / 繁體中文 (zh-TC) / English (en-US)`。截图 `.out\evidence\alpha21a-settings-lang-order.png`。
4. 设置→外观：8 套皮肤（深色、浅色、机架灰·电光蓝、青柠绿·炭黑灰、烈焰橙·深夜黑、晴空蓝·雪雾白、丁香紫·晨雾灰、曜石黑·荣耀金），均不带 `*`；UIA SkinList 输出同上。截图 `.out\evidence\alpha21a-settings-skin-files.png`。
5. 主界面工具栏垃圾桶按钮（screenshot `alpha21a-main-toolbar-trash.png`）：为线性 PR 风格（提手 + 盖 + 梯形桶身 + 三竖槽），与轨道头同款；皮肤深色/简体中文（沿用旧 prefs）启动正常，855 ms 显示窗口。
6. 图标：`ExtractAssociatedIcon` 取 publish exe 的 32×32 与桌面副本同为最新设计；`图标\LiteCut.ico` 与 Assets\litecut.ico 哈希一致。

说明：用户说“不用全量测试”；本轮仍运行全量确认无回归（90/90，含新增 3 条：i18n 文件覆盖内置且简繁相邻、皮肤文件覆盖内置、AppPaths 目录布局）。安装/卸载流程未在本机运行（未要求）。

### T17 补记（2026-12-19 晚）：繁体语言代码改名 zh-TC

- `lang\` 下繁体语言包文件由 `zh-TW.json` 改名为 **`zh-TC.json`**（文件内 `locale` 同步为 `zh-TC`）；重新打包后 `.tmp\publish\lang` 与 zip 内均为 `en-US.json / zh-CN.json / zh-TC.json`，无 `zh-TW.json`。
- 语言列表顺序仍为 简体中文、繁體中文、English（繁中跟随简体）。
- 旧偏好文件里 `"language": "zh-TW"` 会由 `Preferences.Normalize` 自动改成 `zh-TC`（新增单测 `i18n: 旧偏好 zh-TW 自动迁移为 zh-TC`）；全量 91/91。
- 本轮未重跑真机（用户正在运行的 LiteCut 实例占着单实例互斥，未去关闭它）；冷启动/内存沿用上午实测。
- 已知遗留（用户要求留到下一版）：**英文界面模式下皮肤列表的名称仍是中文**（见 issues.md I-103）。

## T18  v0.9.0 编辑手感（阶段 B）与发布（2026-12-19 晚）

**环境**：源码 `I:\software\LiteCut`；`dotnet build LiteCut.slnx -c Release` → 0 警告 0 错误；全量测试 **110/110 通过**（约 3.6 s；较上一版 91 条新增 19 条 `PrModelTests`）。最终产物由 `scripts\make-package.ps1` 重新生成：`dist\LiteCut-v0.9.0-win-x64-green.zip`（99,427,068 B / 94.8 MB）、`dist\LiteCut-v0.9.0-win-x64-setup.exe`（69,702,089 B / 66.5 MB）；publish exe FileVersion `0.9.0.0`、ProductVersion `v0.9.0`；冷启动 1116 / 855 / 877 ms（最大 1116 ms），空闲 WorkingSet 164.2 MB / Private 128.4 MB。

**自动化覆盖（已通过，`tests\LiteCut.Tests\PrModelTests.cs`）**：
- A7：默认目标轨 V1/A1；`SetTarget` 可撤销；`PasteAt(insert:true)` 按类型落目标轨 V2；覆盖粘贴仍落原轨；`DeleteTrack` 后目标回退到存在的轨；`Ctrl+9 / Ctrl+0` 循环调用的 `SetTarget`。
- A9：多轨占用区间并集求空隙；`FindNextGap/FindPrevGap` 前后跳转与边界 null。
- A6：`RippleTrimEnd/RippleTrimStart` 波纹位移下游、夹取素材上限/头部、≥1 帧、入点 SourceIn 随动。
- A5：Q（剪辑内裁头 / 空隙延长左侧 / 前无剪辑无变化）、W（剪辑内裁尾 / 空隙移动下一剪辑 / 末尾无变化）、E（向右延长被播放头或素材上限夹取、向左扩展用 SourceIn、多选计数）。
- A3：`RollAt` 两侧联动总时长不变、素材尾/头/≥1 帧夹取、不相接返回 false。
- A4：`Slip` 只改源入点并夹取；`Slide` 需左右紧邻，移动中间并带动两侧。
- A10：`Speed` 默认 1、归一化夹 0.1..20、`SourceSpanUs = round(dur×speed)`、`Clone` 复制、`ExportPlanner` 在 Speed≠1 时追加 `speed-not-rendered:<id>` 警告、属性面板/状态栏提示。
- 回归：原有 91 条测试（含真实 ffmpeg 导出、代理、波形、17 条集成/播放、i18n 三语、皮肤 8 套、AppPaths、zh-TC 迁移等）全部通过；测试夹具已迁到 `tests\fixtures\`（`TestPaths.FixturesRoot`），在 `.tmp\fixtures` 临时移走的状态下同样 110/110 通过（随后已恢复）。

**真机手测步骤（T18，尚未人工逐项执行——需用户方便时做；动作前先关掉正在编辑的 LiteCut，避免单实例互斥/未保存工程丢失）**：
1. 准备：用发布目录 `.tmp\publish\LiteCut.exe` 打开一个含 V1/V2 视频轨、A1/A2 音频轨、两段相接剪辑的工程（可先在时间轴拖入素材并分割成两段）。
2. A7：点 V2 轨道头空白处 → V2 左侧亮蓝竖条，状态栏“目标轨：V2”；点 V1 切回。`Ctrl+9` 在视频目标轨间循环、`Ctrl+0` 在音频目标轨间循环；鼠标悬浮轨道头有“点此设为目标轨…”提示。选中某剪辑 `Ctrl+C`，把播放头放在空隙，切目标轨 V2 后按 `Ctrl+Shift+V`（插入粘贴）→ 剪辑落在 V2；`Ctrl+Z` 撤销。
3. A6：选中 V1 某剪辑后连按 `Ctrl+←` 8 次 → 出点逐帧缩短并带动下游（每次独立撤销步）；`Ctrl+→` 延长到素材尾被夹住；`Ctrl+Shift+→` 一次 5 帧；`Ctrl+Alt+Shift+→/←` 改入点（Start 不动、源入点随动、下游平移）。
4. A5：把播放头放在剪辑中间按 `Q` → 该剪辑被波纹裁头；播放头放到空隙按 `Q` → 左侧剪辑出点延长到播放头。播放头在剪辑中间按 `W` → 该剪辑出点裁到播放头并带动下游；空隙中按 `W` → 右侧下一剪辑起点移到播放头。选中剪辑、播放头在其后按 `E` → 选中延长到播放头（覆盖不波纹）。
5. A3：`Alt`+拖 V1 上两端相接剪辑的交界 → 两侧一起伸缩（总时长不变），状态栏 `变更：ROLL`，松手一条撤销，Esc 取消；非相接位置不进入 Roll。
6. A4：选中剪辑 `Ctrl+Alt+←/→` → 只改素材入点（位置/时长不变）；三明治（左中右紧邻）按 `Alt+←/→` → 中段移动、两侧伸缩，`Alt+Shift+←/→` 5 帧；无左右紧邻时状态栏提示受限。
7. A9：`Shift+;` 下一个空隙、`Ctrl+Shift+;` 上一个空隙（剪辑菜单里同样有“上一个空隙 / 下一个空隙”）；无更多空隙时状态栏提示。
8. A10：手工把 `.lcproj` 中某剪辑 `speed` 改为 `2` 后打开，属性面板/状态栏应提示“含变速剪辑（未渲染变速，按 1× 导出）”，导出警告 JSON/界面出现 `speed-not-rendered`；不改动原始素材。把 `speed` 写 `0`/`-1`/`25` 应被归一化为 1 或 20。
9. 发布检查：`SHA256SUMS.txt` 三行可 `Get-FileHash -Algorithm SHA256` 对上；`LICENSE`/`THIRD-PARTY-NOTICES.md`/`BUILD.md` 在仓库根；`tests\fixtures\` 在仓库内；可在干净目录按 `docs\BUILD.md` 验证 `dotnet restore/build/test`（本轮未做干净目录预演）。
10. 安装/卸载：**未在本机运行**（需用户授权）；按 1.0 DoD 在授权后验证一次安装 → 启动 → 卸载。

**未做/限制（诚实记录）**：
- 以上 1–8 的键鼠真机步骤**没有人工按过**：本轮只跑自动化与打包（避免在用户可能正在使用的桌面实例上操作）。语义与键位映射由自动化测试覆盖，但手感/焦点冲突（例如文字框内快捷键被忽略、Alt 菜单激活）需真机确认。
- T15 待复核项（预览手柄连续操作、播放中带文字预览等）本轮未逐项人工复核。
- I-104 图标缓存未清（需用户授权）；I-103 英文皮肤名已修复并有测试，但英文界面真机截图未重拍。
- 安装/卸载未在本机运行；T18 键鼠手测未人工逐条按过（见 HANDOFF 与 issues I-114）。已做：本地 `git init -b main`、首次提交、annotated tag `v0.9.0`；干净克隆预演通过（克隆 → 按 BUILD.md 补 `tools\ffmpeg\ffmpeg.exe` → build 0 警告 → 110/110 通过 3.5s）。已推送公开仓库 `playfox2025/LiteCut`（main+tag `v0.9.0` = `2a455ec`）。

### T18 真机记录（2026-12-19 22:30 追加；用户已授权安装到 `C:\Users\Administrator\Desktop\新建文件夹` 并做其他测试）

> 上方「未做/限制」是当日下午发布前的状态；以下是随后获得用户授权（m05023：「仓库名就软件名行不？公开的。测试安装你在C:\Users\Administrator\Desktop\新建文件夹 装一下就行。其他的测试你可以做了」）后的实际结果。

- 安装：`dist\LiteCut-v0.9.0-win-x64-setup.exe /S /D=C:\Users\Administrator\Desktop\新建文件夹` → exit 0（8.3 s）。安装目录内 `LiteCut.exe` 与 `.tmp\publish\LiteCut.exe` SHA256 一致；桌面 `LiteCut.lnk`、开始菜单 `LiteCut\LiteCut.lnk` 与 `Uninstall.lnk` 存在；注册表卸载项有 `DisplayName=LiteCut v0.9.0`、`DisplayVersion=v0.9.0`、`Publisher=LiteCut`、`InstallLocation=...\新建文件夹`、`UninstallString="...\新建文件夹\Uninstall.exe"`、`DisplayIcon="...\LiteCut.exe,0"`；`HKCU\Software\LiteCut InstallDir`；`HKCU\...\App Paths\LiteCut.exe` = exe 路径。首次启动（无参）窗口标题「LiteCut — 未命名」约 1155 ms；`Config\` 自动生成 preferences/logs/cache/proxies。
- 真机（已装副本打开 `.tmp\alpha40-verify\t18.lcproj`；V1=A/B/C 各 1 s（同一 clip 测试.mp4 各从 0 起）、A1=D.mp3、A2 空；正常化的显示序 V2→V1→A1→A2；粘贴测试后 V2 有 B.mp4 3–4 s）：
  1. A7：点轨道头 V1/V2 → 蓝条移动、状态栏「目标轨：V1/V2」；`Ctrl+9` V1→V2→V1、`Ctrl+0` A1→A2→A1；选中 V1 的 A.mp4 → 蓝条与目标自动变为 V1（I-115）；曾在旧构建验证 `Ctrl+C` → `Ctrl+Shift+V` 插入粘贴到 V2（V2 出现 3–4 s 的 B.mp4），状态「已插入粘贴 1 条剪辑」，TimelineStats 5 段·4 s。
  2. A6 出点：`Ctrl+←`×8 → A(0..733336)、B start 733336、C start 1733336（其余轨不动）；`Ctrl+→` → 766669；`Ctrl+Shift+→` → +5 帧；连按 `Ctrl+→`×40 → A dur 夹到 2,000,000（素材长度），B start 2,000,000、C start 3,000,000，超限后状态「已到修剪边界，无法再修剪」。
  3. A6 入点：`Ctrl+Alt+Shift+→` → dur 1,966,667、SourceIn 33,333、B start 1,966,667、C 2,966,667（下游随动）；`Ctrl+Alt+Shift+←` → 复原 dur 2,000,000/sourceIn 0/B 2,000,000/C 3,000,000；再按 ← → 提示边界。
  4. A5 Q（播放头 3.0 s）：状态「已到修剪边界，无法再修剪」，无变化（V1 B End=3.0 s 正好在播放头，A1 D 的素材 2.2 s 已到素材尾）→ 仅验证边界，**裁剪生效场景未验**。
  5. W / E / Roll / Slip / Slide / 空隙导航 / Speed 提示：**未真机验证**（仅自动化 112/112 与代码走查）。
  6. T15 待复核项：**未复核**（预览手柄连续操作、文字面板逐项、导出、播放中带文字预览、导出临时目录清理等）。
- 中断说明：22:27 前后自动化键盘焦点失灵（`focus ok=False`，前台窗口不是 LiteCut），模拟按键落入用户输入法/输入框；用户提示后已停止全部模拟键鼠，不再对已装实例做键盘操作。后续请按上方步骤 1–10 人工过一遍（尤其 3–8）。
- 追加修复（I-115 选择跟随目标轨 / I-116 Timeline.StatusMessage 订阅 / I-117 轨道显示序归一化）后：构建 0 警告、测试 **112/112**（3.4 s）、重新打包：绿色包 99,427,946 B（SHA256 `df5bb4a5b50ebc9393058fddd09084ecd8933fa2734ef5c6b0deea3da9243854`）、安装程序 69,706,403 B（SHA256 `6a4af9b23e226cc7a51fecaaf1c94e43d5283c5fe7cbea1dabffd4ae69ce9f9e`）、冷启动 1229/930/855 ms（max 1229）、空闲 WS 168.3 / Private 129.3 MB；SHA256SUMS 已同步；已重装到同一目录。
- I-104 图标缓存：仍未清（需用户明确授权再动 Explorer）。
- GitHub：用户已确认 `LiteCut` 公开仓库；推送结果见仓库根/REPORT。

## T19  v0.9.1 播放音频截断修复（I-119 / GitHub #3）（2026-12-20）

| 项 | 结果 | 证据 |
|---|---|---|
| 构建/测试 | 通过 | `dotnet build LiteCut.slnx -c Release` 0 警告 0 错误；`dotnet run --project tests\LiteCut.Tests -c Release` **113/113**（3.4 s），新增 PCM 峰值回归用例 |
| 根因确认（真代码复现台，修前） | 通过 | 4K 从 0 播 10 s：audioPos 停在 2,816,000 µs（33×16 KiB 缓冲）；`LastError` 空、日志无异常 → 与桌面日志一致 |
| 修后：4K 从 0 播 20 s | 通过 | audioPos 20,209,270 µs、peak 1.0000、日志无 `audio-feeder-failed` |
| 修后：MP3 从 17.000340 s 播 6 s | 通过 | audioPos 6,207,958 µs（修前 256,000 µs） |
| 修后：MP3 从 0 播 20 s（跨 13.54 s 命中点） | 通过 | audioPos 20,044,250 µs |
| 打包 | 通过 | 绿色包 99,428,319 B（SHA256 `7c6340f3925ba47d84945ebd1a304bfdd1e50f66953c68a1cb718c33cfb804fe`）、安装程序 69,707,672 B（SHA256 `9a8d93349004b4027628f66f32d9363b873ae6d2d5e3e5417cf5ace8e83a56db`）、SHA256SUMS 同步；冷启动 1904 / 871 / 857 ms（max 1904）；空闲 WS 164.4 MB / Private 127.3 MB |
| 桌面安装版 GUI 手测 | **未做** | 安装副本仍 v0.9.0；等用户在场/许可后再装 v0.9.1 并点播 4K/MP3 复核 |
| 安装/卸载 | **未做** | 同上 |

复现台：`.tmp\repro-real`（`repro-real.csproj` 引用 `src\LiteCut.App\LiteCut.App.csproj` 真实代码；`Program.cs` 用 `AudioPlayer.TryStart` / `PlaybackVideoPump` + 反射注入 `App.Paths/Log`；测试时把设备音量置 0 静音）。PCM 扫描文件 `pcm4k.s16` / `pcm_mp3.s16` 同目录。
## T20  v0.9.1-12201505 播放画面缩小修复（I-121）（2026-12-20）

| 项 | 结果 | 证据 |
|---|---|---|
| 构建/测试 | 通过 | `dotnet build LiteCut.slnx -c Release` 0 警告 0 错误；`dotnet run --project tests\LiteCut.Tests -c Release` **114/114**（3.7 s），新增 `FitFrameSize` 回归用例 |
| 根因 | 已确认 | 暂停静帧走 `FrameService.ExtractAsync`（`force_original_aspect_ratio=decrease` 无 pad，位图 2.389:1）；播放帧走 `VideoPumpPolicy.BuildArgs`（`scale=1280:720:…decrease,pad=1280:720:…`，位图 16:9）→ `PreviewSurface` 按位图尺寸 `LayerGeometry.Fit`：暂停 2579×1080、播放 1920×1080（小 25%，内层实际内容 1280×536 再小） |
| 修复后几何 | 通过 | 真 `PlaybackVideoPump`（引用真实 App 程序集）在 `Replay 2026-11-14 10-30-59.mp4` 50 s 起播：520 ms 内 8 帧、全部 1280×536、按 30 fps 节拍、无 stderr；`LayerGeometry.Fit(2580,1080,1280,536)=2579.1×1080.0`；修前 1280×720 → 1920.0×1080.0 |
| 帧内容 | 通过 | 真实 ffmpeg 8.0.1 取 1 帧 rawvideo：新画布 1280×536（2,744,320 B）内容行 0..535 铺满；旧画布 1280×720（3,686,400 B）内容仅行 92..627（上下黑条）；暂停 PNG 652×273 |
| 单测边界 | 通过 | 中档 1280×536 / 高档 1920×804 / 低档 854×356 / 竖屏 1080×1920 → 404×720 / 16:9 源 1280×720 不变 / 未知尺寸兜底 / 奇数取偶 / `BuildArgs` 含 `pad=1280:536` |
| 打包 | 通过 | 绿色包 99,428,647 B（SHA256 `97b7f9b87b88f27291f4a2b3849a07f88597fad381ecdb713cdc9094d228f6b0`）、安装程序 69,680,907 B（SHA256 `092dbbcc323e3c092a6233fe95cb204dfa1eb99844771e4da03208532fe1504c`）、`dist\SHA256SUMS.txt` 已同步并逐行 `Get-FileHash` 对上；publish exe FileVersion 0.9.1.0、ProductVersion v0.9.1-12201505+fa3a29c；publish DLL 含 `FitFrameSize` |
| 冷启动 / 空闲内存 | 通过 | 15:07 按新命名重打包时用户已关闭 LiteCut：冷启动墙钟 1321 / 1116 / 1074 ms（max 1321，<2 s）；空闲 WorkingSet 163.4 MB / Private 127.8 MB（<300 MB）。首次打包时 PID 32200 在运行 → 检测跳过测量并警告，`-MeasureOnly` exit 0 |
| 桌面安装版 GUI 复测（播放后画面是否不再缩小） | **未做** | `Desktop\新建文件夹` 副本是用户自己更新的 v0.9.1 且正运行；等用户装 v0.9.1-12201505 后按「暂停看尺寸 → 播放看尺寸应一致」复核 |
| 安装/卸载 | **未做** | 同上 |

命名：本版原拟 v0.9.2；按用户「小修复不升版本号、原版本号加 -MMDDHHMM 尾缀」规则改为 v0.9.1-12201505（12-20 15:05）重打包发布，v0.9.2 tag/release 已撤回。

复现台：`.tmp\i121-verify\pumpcheck`（`pumpcheck.csproj` ProjectReference `src\LiteCut.App\LiteCut.App.csproj`；`Program.cs` 调真实 `PlaybackVideoPump` 与 `LayerGeometry.Fit`）。原始帧 `new_1280x536.raw` / `old_1280x720.raw` 与暂停样张 `paused_652x324.png` 同目录（`.tmp` 不入库）。

## T21  Alpha_v0.9.2 预览代理体验改造（I-120 / GitHub #2）（2026-12-28）

| 项 | 结果 | 证据 |
|---|---|---|
| 构建 | 通过 | `dotnet build LiteCut.slnx -c Release` → 0 警告 0 错误（3.0 s） |
| 全量测试 | 通过 | `dotnet run --project tests\LiteCut.Tests -c Release --no-build` → **118/118**（4.1 s），新增 `PreviewSourceTests` 4 例 |
| 真实 ffmpeg 端到端 | 通过 | 样例 2580×1080@30 2 s → `ProxyService.TranscodeAsync` 720p 预设 → 产出 `1280×536` h264 yuv420p（21:9 无补边）→ `MediaProbe` 实测 1280×536/h264/yuv420p → 解析器 `IsProxy=true`、`CanvasWidth=1280 CanvasHeight=536`、`NeedsBuild=false`；耗时 722 ms，无 `.part` 残留 |
| 默认值/迁移 | 通过 | 新 `Preferences` 默认 `PreviewSource="original"`；旧 `preview.quality`：auto→原画，high/medium/low→1080p/720p/540p（按规格匹配/补建），迁移后旧字段置空不再覆盖用户后续选择（单测） |
| 规则/解析器 | 通过 | `ProxyPolicy.NeedsProxy`：非视频/离线→false；h264+yuv420p+尺寸帧率不超预设→false；hevc/10-bit/超尺寸/超帧率→true（单测）；`Resolve`：原画直放、代理命中、缺代理需重建、规格变更旧文件不复用（单测 + 实测） |
| 预设列表/排序 | 通过 | 单测：`ProxyPresets` 列表顺序读写往返、`MovePreset` 前移/后移/越界、`ActivePreset` 按 id 或默认第一个、非法编辑被丢弃并保留原名（`CoreTests`/`PreviewSourceTests`） |
| 规格文件名/清理 | 通过 | `ProxyFileName` = `{id}-{w}x{h}@{fps}.mp4`；`CleanupUnused` 删除无主旧文件/旧式 `{id}.mp4`/`.part` 残件、保留被现存预设规格引用的文件（单测） |
| 三语 | 通过 | 三套语言各 387 键；脚本核对代码/XAML 引用的键在 zh-CN / zh-TC / en-US 里均存在；旧 `preview.quality.*` 已删 |
| 打包 | 通过 | 绿色包 `dist\LiteCut-Alpha_v0.9.2-win-x64-green.zip` 99,445,474 B，SHA256 `ae1d28207d0aa04e8d1feccca767daffa503bf4b7b939163a45123d1f8736a05`；安装程序 `dist\LiteCut-Alpha_v0.9.2-win-x64-setup.exe` 69,716,168 B，SHA256 `67831a9eff975cd531ffd2bd9ad9e2bcf0de6e3c026e1a4ec0e15790c5b9e2fe`；`dist\SHA256SUMS.txt` 同步 |
| 版本资源 | 通过 | publish exe/dll FileVersion 0.9.2.0、ProductVersion `Alpha_v0.9.2+34adec46…`；setup FileVersion 0.1.0.0、ProductVersion `Alpha_v0.9.2`；publish 的 Core.dll 含 `ProxyPolicy/PreviewSourceResolver/CleanupUnused`，LiteCut.dll 含 `ProxyGenerationQueue/UpdateSourceCombo` |
| 冷启动 / 空闲内存 | 通过 | 1154 / 953 / 939 ms（max 1154，< 2 s）；空闲 WorkingSet 177.3 MB / Private 133.6 MB（< 300 MB） |
| 开发版冒烟启动 | 通过 | Release exe 起进程 5 s：主窗标题 `LiteCut — 未命名`；日志 `startup ms 1873`、`selfcheck ok=true ffmpeg=true missingEncoders=` 正常；无启动崩溃 |
| 桌面 GUI 手测（设置页点选/拖动排序、快捷栏即时刷新、切原画/代理播放、后台代理生成提示、三语言三皮肤） | **未做** | 本会话 Computer Use 取用该应用超时未获授权（APP_ACCESS_TIMED_OUT），未做任何真实窗口点击；需用户安装 `Alpha_v0.9.2` 后人工验收 |
| 安装/卸载 | **未做** | 未在本机执行安装程序/卸载流程 |
| 首播顿挫 / 音画不同步（#2 其余两项） | **未做** | 仍为遗留：4K 原画首播卡顿策略、音频时钟/PTS 调度本轮未改 |

## T22  Alpha_v0.9.3 播放引擎重做（M0–M6 部分达成）（2027-01-01）

| 项 | 结果 | 证据 |
|---|---|---|
| 构建/测试 | `dotnet build LiteCut.slnx -c Release` 0 警告 0 错误；`dotnet run --project tests\LiteCut.Tests -c Release` 127/127 | 本轮命令输出 |
| M3 单视频层 GUI（nana 4K60 H.264） | mf-hw played：decoded 802 / presented 785 / dropped 0 / stalls 2–3 / firstFrame 104–186 ms；trace PTS 严格单调、0 回退；屏幕逐帧采样与 trace 对齐 | `.out\evidence\playback-engine\m3\` |
| M4 WASAPI 主时钟（audio5） | clock=wasapi，|lag| p50 6.4 / max 8.3 ms（≤ ½ 帧）；seekErr 945 µs；10 分钟 `drift-silence-600s` clock 600.000 s、|lag| max 11.4 ms、underrun 1920（0.04 s） | `.out\evidence\playback-engine\m4\`、`docs\PLAYBACK-ENGINE-PLAN.md` §20 |
| M5 四层 GPU 合成 | m3-multi：两路 4K + PNG + 文字，sceneBlits 605 / sceneLayers 2420，与 legacy 静帧并排一致 | `.out\evidence\playback-engine\m5\` |
| M6 暂停同源 | 暂停保留最后一张场景帧（时间码 00:00:10:05，无「播放中」） | `.out\evidence\playback-engine\m6\paused-keep-scene.png` |
| M6 暂停态 scrub | 点击标尺 15.9 s：`ps-seek target=10899841` 同会话，时间码立刻 00:00:15:26；落定 2.5–4.7 s（慢，不计通过） | `.out\evidence\playback-engine\m6\paused-after-seek*.png` |
| playback-stats | 13 s 跑：22:03:17.895 输出 `playback-stats pos=9995784 lagUs=-8076 presented=600 dropped=0`；停止 summary presented=792 sceneBlits=792 | `.out\evidence\playback-engine\m6\applog-playback-stats.log` |
| 打包 | green 99,498,055 B / setup 69,746,304 B；冷启动 2212/1738/1751 ms（复测 2183/1794/1740 ms，**最大 > 2 s 未达标**）；空闲 WS 205.2 MB / Private 192.0 MB | dist\、make-package.ps1 输出 |

未验证：预热点、后台让路、设备丢失/多显卡/旋转/VFR/10-bit 回退、`WriteableBitmap` 回退、专用对照（空隙/离线/选框/HiDPI）、seek 精确帧 ≤200 ms。


---

## Alpha_v0.9.4 验证（2027-01-01，M6 补全）

构建 `dotnet build LiteCut.slnx -c Release` 0 警告 0 错误；`dotnet run --project tests\LiteCut.Tests\LiteCut.Tests.csproj -c Release --no-build` 127/127 通过（5.9 s）。

| 项 | 结果 | 证据 |
|---|---|---|
| M6 旋转元数据 | rot90 竖画幅与 ffmpeg autorotate 相关 0.9515（vs cw 参考 −0.9469）；rot180 与 auto180 相关 0.9601 | `.tmp\m3-verify\m6-rot90-native\`、`m6-rot180-native\`；plan §25 |
| M6 兼容/回退矩阵 | VFR 按真实 PTS 选帧；MKV mf-hw 直开；10-bit 降 8-bit NV12 可播（HDR 色调映射未做）；mf-sw/ffmpeg 回退 ok | `.out\evidence\playback-engine\m6\compat\README.md`；plan §24 |
| M6 呈现回退 | `LITECUT_PRESENT=wbm`：nana 310/310/310 err=""；multi 443 presented / 329 sceneBlits / 1316 layers，画面一致 | `.out\evidence\playback-engine\m6\`；plan §26 |
| M6 预热点/热起播/scrub | 首帧 99.6 ms；原生 333 帧 dropped 0 err=""；热起播 40/42 ms；scrub 后 35 ms 复用 in-flight seek；60 步逐帧 6 次合并 seek | `.tmp\m3-verify\` logs；plan §27 |
| M6 停播 30 s 空闲释放 | prepare → `native-preheat-released afterMs=30000`（实际 ~30034 ms）；释放后按 Play 重新 `native-engine-start`，playback-stop presented=176 dropped=0 err="" | `.out\evidence\playback-engine\m6\`；plan §28 |
| M6 波形构建让路 | `waveform-yielded` 在 playback-start 后 43 ms 取消；停播后缓存重建 97,640 B | plan §28 |
| 打包实测 | green 99,501,468 B / setup 69,749,577 B；冷启动 1829/1445/1514 ms（最大 < 2 s ✓）；空闲 WS 204.7 MB / Private 188.4 MB（< 300 MB ✓） | `dist\SHA256SUMS.txt`、make-package.ps1 输出 |

未验证/未达：seek 精确帧落定慢（A5 ≤200 ms 未达）；多图层偶发长缓冲未定位；设备丢失/多显卡专门用例、HDR 色调映射、空隙/离线/选框/HiDPI 对照未做；锁屏/RDP 前缓冲不可用未真机验证。
