# PR（Premiere Pro）操作逻辑分析 —— 给 LiteCut v0.2 的落地稿

> 目的：把 PR 的**编辑语法**拆成可实现的运算，指出 LiteCut v0.1 的编辑内核缺哪几块、按什么顺序补、每块怎么验收。
> 参照对象：本机 `D:\PR 2025`（Premiere Pro 2025 / 25.5）随装的默认键盘映射
> `D:\PR 2025\Adobe Premiere Pro 2025\Keyboard Shortcuts\zh\Adobe Premiere Pro Defaults.kys`，共 330 条绑定。
> 依据的 LiteCut 现状：`src\LiteCut.Core\Editing\EditSession.cs`（597 行）、`src\LiteCut.Core\Model\ProjectModels.cs`、`docs\SPEC.md` §3.4 / §5.2 / §6。

---

## 0. 一句话结论

PR 不是「带按钮的播放器」，而是**时间轴上的三数代数 + 编辑点语法**：

> 每个剪辑只有三个自由量 `(start, dur, srcIn)`，所有编辑动作都是对这三个数的写；
> 界面上那些「波纹」「滚动」「滑移」「滑动」「插入」「覆盖」，只是**写哪三个数、要不要动下游**的六种组合。

LiteCut v0.1 只实现了其中两种（覆盖式移动 / 单边修剪），所以「像 PR」这件事目前差的是**内核里的 4 个方法**，不是界面。

---

## 1. 骨架：三层对象 + 四个时间坐标

### 1.1 对象层（PR 与 LiteCut 对齐）

| PR | LiteCut | 说明 |
|---|---|---|
| Project（.prproj） | `ProjectDocument` + 落盘 `*.lcproj` | 一个工程文件 |
| Sequence（序列） | `SequenceSettings` + `Tracks` | 时间轴的容器，决定分辨率/帧率/采样率 |
| Track（轨道，V1/V2/A1/A2…） | `Track { Kind, Index, Muted, Clips }` | LiteCut 固定 4 轨（SPEC D15）是对的起点 |
| Clip（剪辑，素材在时间轴上的实例） | `Clip { StartUs, DurationUs, SourceInUs, … }` | **一个素材可以出现多次，各自独立** |
| Media / Project Item（工程素材） | `Asset` | 只读；剪辑引用它的某一区段 |

**关键点（PR 的心智模型）**：剪辑是**素材上的一段窗口**，不是素材本身。同一个 `Asset` 在时间轴上可以出现 N 次，改动其中一个的 `srcIn` 不影响其他。LiteCut 的 `Clip.AssetId + SourceInUs + DurationUs` 已经正确表达了这一点——这一层不用改。

### 1.2 四个时间坐标

对一个剪辑来说，同一帧有两个身份：

```
序列时间轴：  start ──────────────────► start+dur
              │          ↑ seqTime(t)
素材媒体时间： srcIn ──────────────────► srcIn + dur×speed
                              ↑ mediaTime(t) = srcIn + (t - start)
```

| 坐标 | 含义 | LiteCut 字段 |
|---|---|---|
| `seqTime` | 这张画面在成片里出现的位置 | `StartUs`（派生 `EndUs`） |
| `mediaTime` | 这一帧在源文件里的位置（seek 用） | `SourceInUs + (t - StartUs)` |
| `srcIn` | 素材窗口的入口 | `SourceInUs` |
| `dur` | 窗口长度 = 在时间轴上占多久 | `DurationUs` |

**不变式（v0.2 必须写成断言）**：

```
I1  Clip.DurationUs >= 1 帧
I2  Clip.SourceInUs >= 0
I3  Clip.SourceInUs + Clip.DurationUs × speed <= Asset.DurationUs     // speed 现为 1
I4  同一轨道内任意两剪辑 [Start, End) 不重叠
I5  SequenceEndUs = max(clip.EndUs)（空序列 = 0）
I6  轨道内 Clips 按 StartUs 升序（Normalize 保证）
```

I3 是 v0.1 最容易漏的一条：向右拖尾（`TrimEnd`）时如果剪辑素材不够长，PR 会**顶住不放**（而不是把 duration 拉长到黑洞）。SPEC §3.4 写了上限，v0.2 里 slip / roll 也要共用这条夹取。

### 1.3 精度陷阱：整数微秒装不下 1 帧（v0.1 已中招，已修）

`fpsNum/fpsDen = 30/1` 时 1 帧 = 33333.33… µs，`long` 微秒**无法精确表示**。`FrameRate` 里的换算本身是对的（`FrameToUs(frame) = frame×1e6×Den/Num`，从帧号算，不累加）；问题出在**调用点用「当前位置 + 一帧」**：

```csharp
// 修复前 MainWindow.xaml.cs:596-597（StepFrames）
var frame = _session.Document.FrameRate.FrameDurationUs;      // 33333
var target = Timeline.PlayheadUs + frames * frame;            // 累加 → 漂移
```

实测后果：连按 → 30 次后播放头 = 999,990 µs，而第 30 帧的真实起点是 1,000,000 µs；`UsToFrame(999990)` 判为第 29 帧，于是**时间码 `00:00:01:00` 永远按不到**（按到第 31 下会直接跳到 `00:00:01:01`）。这类误差每秒累积 10 µs，长片里会体现为「逐帧对齐不上」。

**规则（已落到代码）**：时间以 µs 存储，但**帧相关运算先换成帧号，再从帧号换回 µs**：

```csharp
// MainWindow.StepFrames 现在：
var endFrame    = fps.UsToFrame(SequenceEndUs);
var targetFrame = Math.Clamp(fps.UsToFrame(PlayheadUs) + frames, 0, endFrame);
PlayheadUs      = fps.FrameToUs(targetFrame);
```

v0.2 的逐帧修剪（`Ctrl+←→`）、`Shift+←→`（5 帧）、吸附、Q/W 全部要守这条。
**验收**：从 0 逐帧前进 300 次，位置必须等于 `FrameToUs(300)`（= 10,000,000 µs，而不是 9,999,900）。

---

## 2. 六种基本编辑：谁变、下游动不动

这是整份文档的核心表。PR 的全部修剪/移动动作都在其中，没有第七种。

设播放头 `p`，被操作剪辑 `c`，改动量 `Δ`（右移为正），下游 = 同轨道 `StartUs >= c.EndUs` 的剪辑。

| # | 动作 | PR 叫法 | start | dur | srcIn | 下游 | 序列长度 | LiteCut v0.1 |
|---|---|---|---|---|---|---|---|---|
| 1 | **覆盖放置** | Overwrite（`.`, 拖放） | 设 | 设 | 设 | 不动 | 可能变长 | ✅ `MoveClip` / `PasteAt` |
| 2 | **插入放置** | Insert（`,`） | 设 | 设 | 设 | **整体右移 Δ** | +Δ | ❌ 缺 |
| 3 | **单边修剪** | Trim（拖边缘） | 左缘+Δ | ∓Δ | 左缘+Δ | 不动 | 可能变 | ✅ `TrimStart/TrmEnd` |
| 4 | **滚动修剪** | Roll（N 工具） | 不动 | 左+Δ / 右−Δ | 右缘+Δ | 不动 | **不变** | ❌ 缺 |
| 5 | **滑移** | Slip（Y 工具） | 不动 | 不动 | **+Δ** | 不动 | 不变 | ❌ 缺 |
| 6 | **滑动** | Slide（U 工具） | **+Δ** | 不动 | 不动 | 左邻∓Δ、右邻±Δ | 不变 | ❌ 缺 |

外加三个**删除**变体（本质是 3 号+位移的复合）：

| 动作 | PR 叫法 | 结果 | LiteCut |
|---|---|---|---|
| 清除 / 提升 | Lift（Delete） | 移除剪辑，**留空隙** | ✅ `DeleteSelection`（留空隙） |
| 波纹删除 | Ripple Delete（Shift+Delete） | 移除剪辑，**后续左移补上** | ❌ 缺 |
| 抽取 | Extract（`'`） | 移除「入出点之间」，后续左移 | ❌ 缺（要先有入出点语义） |

**读这张表的三个结论**：

1. v0.1 有 1 和 3，等于「能拼片，不能剪片」。粗剪能出，精修全废——而精修才是用户每天花 80% 时间的地方。
2. 4/5/6 三个动作**一个字段都不加**，只是对已有字段的不同写法和下游策略。所以 v0.2 不需要改 `*.lcproj` 结构，不需要 `schemaVersion` 升版——**这是最便宜的升级**。
3. 2 号（Insert）才是「时间轴会变长」的唯一入口。没有它，所有「插一段进去」的操作都会变成「覆盖掉别人」，这是 PR 用户第一天就会踩的痛点。

---

## 3. 逐个动作的实现规格（可直接抄成 C#）

以下签名按 `EditSession` 现有风格（`void` + `BeginEdit("标签")` 作用域 + 退出时 `RaiseChanged`），全部要求**单事务、单撤销步**。现有 `BeginEdit/Commit` 已经是对的骨架（`DeleteSelection` 就是这么写的），v0.2 只需让它可嵌套/可合并。

### 3.1 覆盖放置 Overwrite（已有，但要修边界）

```csharp
public void OverwriteAt(string trackId, Clip incoming, long atUs)
```

语义：把 `incoming` 放到 `[atUs, atUs+dur)`，与该区间相交的既有剪辑被裁剪或删除。

```
for each c in track.Clips (逆序遍历以便删除):
    if c.EndUs <= at || c.StartUs >= at+dur:  continue          // 完全在外
    if c.StartUs < at && c.EndUs > atEnd:                        // 被包住 → 一分为二
        right = Clone(c); right.StartUs = atEnd
        right.DurationUs = c.EndUs - atEnd
        right.SourceInUs = c.SourceInUs + (atEnd - c.StartUs)
        c.DurationUs = at - c.StartUs                            // 左段
        insert right
    else if c.StartUs < at:                                      // 右半被覆盖
        c.DurationUs = at - c.StartUs
    else if c.EndUs > atEnd:                                     // 左半被覆盖
        c.SourceInUs += atEnd - c.StartUs
        c.DurationUs  -= atEnd - c.StartUs
        c.StartUs      = atEnd
    else: remove c                                               // 全被覆盖
insert incoming at atUs
```

**边界**：`incoming` 与既有剪辑**首尾相接**（`c.EndUs == at`）不算相交——LiteCut 的 `Clip.Contains` 是开区间，正好对，别改成闭区间。

### 3.2 插入放置 Insert（v0.2 第一优先）

```csharp
public int InsertAt(string trackId, Clip incoming, long atUs)
```

```
d = incoming.DurationUs
// 1) 在 at 处切开跨越的剪辑（与 3.1 的「一分为二」同代码）
// 2) 所有 c.StartUs >= at 的剪辑（含刚切出的右段）整体 start += d
// 3) incoming.StartUs = at，插入
// 4) 序列长度 +d
```

PR 里它还有个「粘贴插入」变体（`Ctrl+Shift+V`，`.kys` 中 `cmd.edit.pasteinsert`），对应 LiteCut 的 `PasteAt` 加一个 `bool insert` 参数即可，别写成两个方法。

### 3.3 波纹删除 RippleDelete

```csharp
public int RippleDeleteSelection()
// 对每个被选剪辑 c：
//   移除 c；同轨所有 c2.StartUs >= c.EndUs 的 → StartUs -= c.DurationUs
// 多选时从右往左处理，避免相互影响
```

「波纹」的定义就是**下游平移**。SPEC D03 的「一次拖动 1 个撤销步」在这里升级为「一次波纹删除 1 个撤销步」，哪怕动了 20 个剪辑。

### 3.4 滚动修剪 Roll（编辑点为中心）

```csharp
public bool RollAt(string trackId, long editPointUs, long deltaUs)
// 前提：存在 A.EndUs == B.StartUs == editPointUs（相邻，中间无空隙）
// 结果：A.DurationUs += delta；B.StartUs += delta; B.SourceInUs += delta; B.DurationUs -= delta
// 总时长不变
// 夹取：A 右侧不得超过素材尾（I3）；B 左侧不得 < 0；两者均不得使 dur < 1 帧
```

这是「交界处拖」的正确语义：v0.1 拖交界会只动一边，另一边留空隙或重叠→被覆盖规则吃掉。PR 用户对交界的默认期待是 **roll**。

### 3.5 滑移 Slip（Y 工具 / `Ctrl+Alt+←→`）

```csharp
public bool Slip(string clipId, long deltaUs)
// c.SourceInUs += delta，dur/start 不动
// 夹取：0 <= srcIn <= asset.DurationUs - dur
```

注意：滑移是**唯一一个不改变时间轴形状、只换内容**的动作。它在 UI 上的标志是「剪辑两端同时出现入/出点预览」。

### 3.6 滑动 Slide（U 工具 / `Alt+←→` 变体）

```csharp
public bool Slide(string clipId, long deltaUs)
// 前提：c 有左邻 L（L.EndUs == c.StartUs）且右邻 R（R.StartUs == c.EndUs）
// c.StartUs += delta
// L: TrimEnd(c.StartUs)              → L.DurationUs += delta
// R: TrimStart(c.EndUs_old + delta)  → R.StartUs += delta; R.SourceInUs += delta; R.DurationUs -= delta
```

PR 里 slide 在没有相邻剪辑时会禁用（光标变禁止）。LiteCut 同样处理，别做成"跳过空隙"。

### 3.7 波纹修剪到播放头 Q / W（PR 里最高频的两个键）

```csharp
public bool RippleTrimPrevEditToPlayhead()   // Q
// 取播放头左侧最近的编辑点 p0 = A.EndUs（A 为播放头左侧那个剪辑）
// A.DurationUs = playhead - A.StartUs
// 同轨所有 StartUs >= p0 的剪辑 shift -(p0 - playhead)
// 若播放头落在 A 内部左侧 → 等价于把 A 变短并整体左移（PR 允许）

public bool RippleTrimNextEditToPlayhead()   // W
// 取播放头右侧最近编辑点 p0 = B.StartUs
// B.SourceInUs += playhead - B.StartUs; B.StartUs = playhead; B.DurationUs -= playhead - B.StartUs_old
// 同轨所有 StartUs >= p0 的 shift -(p0 - playhead)
```

### 3.8 扩展到播放头 E（Extend，**不波及下游**）

```csharp
public bool ExtendSelectedToPlayhead()
// 把选中剪辑朝播放头方向延长/缩短，跨越的部分按 3.1 覆盖（不产生波纹）
```

Q/W/E 三个键的分工正是 PR 手感的关键：**Q/W 动下游、E 不动**。v0.1 只有拖边缘，等于只做了 E 的鼠标版。

### 3.9 剪切速率 Rate Stretch（推迟到 v0.3，但现在留好坑）

SPEC §6 把变速排在 v0.2。若要做，只需在 `Clip` 加 `speed`（double，默认 1）并把所有公式里的 `dur` 与 `srcIn` 关系改为：

```
mediaSpan = dur × speed          // 不再等于 dur
srcOut = srcIn + mediaSpan
```

**代价**：`I3` 的夹取、`TrimEnd` 的上限、`Slip` 的范围全部要乘 `speed`。所以**如果 v0.2 不做变速，就在 `Clip` 里留 `Speed = 1.0` 字段并把公式写成通用式**，否则 v0.3 要把六种操作全部重写一遍。这一条的价值比变速功能本身大。

---

## 4. 三点编辑：PR 的心脏，也是 LiteCut 最大的体验缺口

### 4.1 「点」才是操作对象

PR 的编辑不是"把素材拖进去"，而是四个点的组合：

| 点 | 在哪 | LiteCut 对应 |
|---|---|---|
| 源入点 | 素材窗口的 in | `Asset` + 待放置剪辑的 `srcIn` |
| 源出点 | 素材窗口的 out | `srcIn + dur`（派生） |
| 序列入点 | 时间轴入点或播放头 | `TimelineState.PlayheadUs` / `SequenceSettings.InPointUs` |
| 序列出点 | 时间轴出点 | `SequenceSettings.OutPointUs` |

**给三个点，第四点自动算**：

- 源入 + 源出 + 序列入 → 序列出 = 序列入 + (源出−源入)：这就是 **Insert / Overwrite**
- 源入 + 序列入 + 序列出 → dur 被目标决定，源出反推：这是 **Fit to Fill**（会顺带变速，v0.3 才有）

### 4.2 双监视器的真相：不是两个窗口，是两块「待用区」

PR 有源监视器和节目监视器。新手以为是"看两份画面"，实际是：

> 源监视器 = **一块可以被标记、被反复取用的选区**；节目监视器 = **当前序列 + 时间轴入出点**。

它是**两个独立的选区状态**，不是一个播放器的两种模式。LiteCut v0.1 用单个 Preview 面板 + `PreviewSource` 切换，能出画面，但会出现三个具体病症：

1. **标记串味**：在素材上标了入出点，切到序列后 I/O 不知道标的是谁 → 用户按 I 想标序列，结果改了素材。
2. **无法预演**：不能在"不打断时间轴"的情况下看素材、量长度、找点。
3. **插入/覆盖没有目标**：拖放时"放到哪条轨"靠鼠标位置猜，PR 靠**轨道目标**（见 §5）。

### 4.3 v0.2 建议：不是拆两个窗口，而是拆两套状态

LiteCut 追求秒开、单窗口，**不建议**照抄双监视器布局（会失去轻量优势）。最小可行方案：

```
TimelineState 增加（或新建 SourceState）：
    SourcePreviewAssetId     // 源监视器当前素材
    SourceInUs / SourceOutUs // 素材上的入出点
    SrcTargetV1/SrcTargetV2  // 源轨道补丁
    TargetV1/TargetV2/TargetA1/TargetA2  // 序列目标轨（见 §5）
```

界面只加三个按钮：**插入(,)** / **覆盖(.)** / **适配序列**，和一块「源预览」小窗（可折叠）。这就是 PR 三点编辑的 80% 价值，成本约 1/10。

---

## 5. 轨道目标（Track Targeting）：Insert 的落点在哪

PR 的 `.kys` 里有一组命令证明它是**一等公民**：

| 命令 | 键 | 含义 |
|---|---|---|
| `cmd.tlnav.toggle.all.target.video` | Ctrl+0 | 切换全部视频目标 |
| `cmd.tlnav.toggle.all.target.audio` | Ctrl+9 | 切换全部音频目标 |
| `cmd.tlnav.toggle.all.source.video` | Ctrl+Alt+0 | 切换全部源视频补丁 |
| `cmd.tlnav.toggle.all.source.audio` | Ctrl+Alt+9 | 切换全部源音频补丁 |

- **源补丁（source patch）**决定"素材的哪几条流被取用"（视频/音频）
- **目标轨（target）**决定"落到时间轴的哪几条轨"

LiteCut 固定 V1/V2/A1/A2，正好在轨道头画 4 个目标灯（PR 也是这个位置）。没有它，Insert 只能默认落到 V1，用户会立刻发现"插错了轨"。

最小实现：`TimelineState` 里加 4 个 bool，每次 Insert/Overwrite 找**编号最大**的点亮视频轨（PR 规则：多个目标轨时落到最高那条）。

---

## 6. 吸附 / 同步锁 / 空隙：三个「看不见但决定手感」的机制

### 6.1 吸附（Snap，S 键）

v0.1 已有，候选集含 0/播放头/序列尾/其他剪辑起止/入出点（SPEC §3.4，容差 8px）。PR 多两类，值得补：

- **编辑点吸附优先于剪辑内任意点**
- **拖动时显示吸附线**（PR 会亮一条竖线并变色）

缺失项：吸附的**优先级顺序**。同时命中多个候选时应取最近的、且编辑点优先于播放头以外的软目标，否则用户会觉得"吸到错的地方"。

### 6.2 同步锁（Sync Lock）

PR 的轨道头有小锁图标，**默认全开**。它决定「波纹操作是否影响其他轨道」：

- 开：在 V1 上波纹删除 → A1/A2 同位置的剪辑一起左移（音画同步）
- 关：只动本轨

LiteCut 目前只有单轨波纹的话，**音画会脱同步**——这是个会立刻炸的问题：视频轨波纹删掉 2 秒，音频轨不动，后面全错位。

**v0.2 决定**：波纹类操作（RippleDelete / Q / W / Insert）在"该轨道有已链接音视频"时，**必须默认同时作用于链接对**（LiteCut 已有 `DetachedFrom` / `OriginClipId` / `AudioDetached` 三个字段，正是为链接准备的）。跨轨道任意波纹（sync lock）可留到 v0.3。

### 6.3 空隙导航

`.kys` 里有 `cmd.sequence.findnextsequencegap`（Shift+;）与 `findprevioussequencegap`（Ctrl+Shift+;）。PR 用户常用它跳过黑场。

LiteCut 里这是一个 20 行的方法（在序列末尾与各剪辑边界间找相邻两个剪辑不连续的区间），ROI 极高：

```csharp
public long? FindNextGap(long fromUs)  // 返回空隙起点；无空隙返回 null
public long? FindPrevGap(long fromUs)
```

---

## 7. 撤销粒度：PR 的真相与 LiteCut 的风险

PR 的规则：**一次鼠标交互 = 一个撤销步**（拖动过程中不入栈，松开才提交）。`EditSession` 现在用 `BeginEdit(label)` 作用域 + 退出时快照（`DeleteSelection` 等已是这个模式），方向正确，但要补两点：

- 波纹删除一次可能改动 20 个剪辑、Insert 可能改动整条轨道 → **必须整批一个快照**（现有 `BeginEdit` 已满足）
- 拖动过程中如果每帧 `BeginEdit` 一次，200 步栈会在 3 秒内被填满，用户按 20 次 Ctrl+Z 都退不回去 → 这是可测的 bug

建议把作用域升级成「可嵌套 + 同标签合并」：

```csharp
public IDisposable BeginEdit(string label, bool coalesceWithPrevious = false)
// coalesceWithPrevious: 拖动中的连续微调只保留第一个快照
```

验收：拖动一个剪辑（过程中 60 次调用）后 Ctrl+Z 一次必须回到拖动前。

---

## 8. PR 2025 默认键位速查（用于对齐术语）

从 `Adobe Premiere Pro Defaults.kys` 的 `commandname` 与绑定整理；★ = LiteCut 已实现。

**工具**：`V` 选择 ★ / `A` 前向轨道选择 / `Shift+A` 后向轨道选择 / `B` 波纹修剪 / `N` 滚动修剪 / `R` 速率伸缩 / `C` 剃刀 ★ / `Y` 滑移 / `U` 滑动 / `P` 钢笔 / `H` 手 ★ / `Z` 缩放 ★ / `T` 文字

**编辑**：`,` 插入 / `.` 覆盖 / `Ctrl+K` 在播放头剪切 ★ / `Ctrl+Shift+K` 全轨剪切 / `Q` 波纹修剪上一编辑点到播放头 / `W` 波纹修剪下一编辑点 / `Shift+Q`、`Shift+W` 扩展上一/下一编辑点 / `E` 扩展选中编辑点 / `Ctrl+←→` 微调修剪 1 帧 / `Ctrl+Shift+←→` 5 帧 / `Ctrl+Alt+Q`、`Ctrl+Alt+W` 普通修剪到播放头 / `Shift+Delete` 波纹删除 / `;` 提升 / `'` 抽取 / `Delete` 清除 / `Ctrl+Shift+V` 粘贴插入 / `Ctrl+Shift+T` 切换修剪类型

**三点**：`I`/`O` 标记入出点 ★ / `X` 标记整段剪辑 / `Ctrl+Shift+I`、`Ctrl+Shift+O`、`Ctrl+Shift+X` 清除 ★ / `Shift+M`、`Ctrl+Shift+M` 下/上一个标记 / `M` 添加标记

**播放**：`Space` ★ / `J`、`K`、`L` 梭动 / `Shift+J`、`Shift+L` 慢速梭动 / `Shift+K` 播放到编辑点 / `←→` 逐帧 ★ / `Shift+←→` 5 帧 / `Home`、`End` 序列首尾 ★

**视图**：`S` 吸附 ★ / `\` 缩放到序列 / `=`、`-` 放大缩小 ★ / `Shift+2`、`Shift+3`、`Shift+4` 聚焦源/时间轴/节目监视器

**其他**：`Ctrl+0`、`Ctrl+9` 视频/音频目标轨 / `Ctrl+Alt+0`、`Ctrl+Alt+9` 源补丁 / `Ctrl+R` 速度·持续时间 / `Ctrl+L` 链接音视频 / `Ctrl+G` 编组 / `Shift+E` 启用禁用剪辑 / `G` 音频增益 / `Ctrl+Shift+E` 导出帧 / `Ctrl+M` 导出媒体 ★

> ⚠️ **冲突**：LiteCut SPEC §2.3 把 `M` 定义为静音，PR 里 `M` 是**添加标记**（静音是轨道头上的按钮）。若以后要跟 PR 手感对齐，建议标记改用 `Shift+M` 系或在设置里可重绑；SPEC 说"以这张表为准直到 specs/shortcuts.md"，所以**现在不要动**，但要在 `issues.md` 里记一条「M 键与 PR 冲突，待用户裁决」。

---

## 9. LiteCut 与 PR 的差距分级

### A. 必须补（v0.2「编辑内核」）—— 不加字段、不升 schema

| # | 能力 | 方法 | 价值 |
|---|---|---|---|
| A1 | 插入放置 | `InsertAt` | 时间轴能变长，粗剪成立 |
| A2 | 波纹删除 | `RippleDeleteSelection` | 不留黑场，粗剪效率 ×3 |
| A3 | 滚动修剪 | `RollAt` | 交界处手感正确 |
| A4 | 滑移 / 滑动 | `Slip` / `Slide` | 精修必需 |
| A5 | Q / W / E | `RippleTrim*ToPlayhead` / `ExtendSelectedToPlayhead` | 键盘剪辑成立 |
| A6 | 逐帧修剪 | `Ctrl+←→` | 精确对齐 |
| A7 | 轨道目标 | `TimelineState.Target*` | Insert 落点可控 |
| A8 | 事务化撤销 | `BeginEdit(coalesce)` | 波纹操作可回退 |
| A9 | 空隙导航 | `FindNextGap` | 检查成片 |
| A10 | `Speed` 字段预留 | `Clip.Speed = 1` | v0.3 变速不重写公式 |

> **状态（v0.9.0，2026-12-19）：A1–A10 全部落地。** A8 / A1 / A2 在 v0.2.0 交付（I-66..I-68）；
> 本版补齐剩余 7 项（I-106..I-112），全量测试 **110/110**，其中 `tests\LiteCut.Tests\PrModelTests.cs`
> 19 条专测 A7/A9/A6/A5/A3/A4/A10。实际接口与快捷键：
>
> | 项 | 落地接口（`src\LiteCut.Core\Editing\EditSession.cs`） | 快捷键 / 手势 |
> |---|---|---|
> | A7 轨道目标 | `TimelineState.TargetVideo` / `TargetAudio`（int 目标轨号，默认 1；未用 4 个 bool）＋ `SetTarget(TrackKind,int)` / `TargetTrack(TrackKind)`；`PasteAt(insert:true)` 按剪辑类型落目标轨；`DeleteTrack` / `RenumberTracks` 后目标回退到存在的轨 | 点轨道头（`V1`/`A1` 区域，左侧亮蓝条＝当前目标）；`Ctrl+9` 循环目标视频轨、`Ctrl+0` 循环目标音频轨（界面层调 `SetTarget`）；状态栏 `status.targetSet` |
> | A9 空隙导航 | `FindNextGap(long fromUs)` / `FindPrevGap(long fromUs)`（全部轨道占用区间并集的空隙，返回空隙起点；无则 null） | `Shift+;` 下一个空隙、`Ctrl+Shift+;` 上一个空隙；菜单「剪辑 → 下一个空隙 / 上一个空隙」 |
> | A6 逐帧修剪 | `RippleTrimEnd(clipId,deltaUs)` / `RippleTrimStart(clipId,deltaUs)`（传入相对变化量，返回 bool；带波纹：同轨下游同量平移；夹取素材上限与 ≥1 帧；入点修剪 Start 锚定、SourceIn 随动） | `Ctrl+←/→` 出点 ±1 帧（`Ctrl+Shift+←/→` ±5 帧）；`Ctrl+Alt+Shift+←/→` 入点 ±1 帧 |
> | A5 Q / W / E | `RippleTrimPrevEditToPlayhead()` / `RippleTrimNextEditToPlayhead()` / `ExtendSelectedToPlayhead()` | `Q` / `W` / `E`（无 Ctrl/Alt） |
> | A3 Roll | `RollAt(trackId,editPointUs,deltaUs)`（A.End==B.Start；总时长不变；夹取 A 素材尾与 B 剩余、≥1 帧） | **Alt + 拖相邻剪辑交界**（吸附到交界后拖动，Esc/取消不提交）；拖动中 `变更：ROLL` 提示与单步撤销 |
> | A4 Slip / Slide | `Slip(clipId,deltaUs)`（只改 SourceIn，位置/时长不变）；`Slide(clipId,deltaUs)`（需左右紧邻，移动中间剪辑并带动两侧） | `Ctrl+Alt+←/→` Slip ±1 帧；`Alt+←/→` Slide ±1 帧、`Alt+Shift+←/→` Slide ±5 帧；多选时逐个尝试（不可作者忽略） |
> | A10 Speed | `Clip.Speed`（默认 1，`Normalize` 夹 0.1..20，NaN/Infinity/≤0 回 1）＋ `Clip.SourceSpanUs` 通用式 `dur×speed`；`Clone` 复制；导出/属性面板 `Speed≠1` 时给 `speed-not-rendered` 警告 + 状态栏提示；**不做变速渲染** | — |
>
> 说明：M 键保留 LiteCut SPEC 的「静音切换」，未按 PR 的「添加标记」（标记是 B 级、尚未实现）；如需改为 PR 绑定请用户裁决。
> 真机按键/拖拽复验步骤见 `docs\VERIFY.md` T18（自动化已覆盖；真机一轮待用户方便时做）。

### B. 可延后（v0.3+）

双监视器全量形态、同步锁跨轨波纹、速率伸缩 UI、转场、关键帧、嵌套序列、多序列、标记、透明通道合成。

### C. 不要抄（与「秒开」目标冲突）

工作区/面板拖拽体系、媒体浏览器、多机位、字幕工作区、Lumetri、代理媒体、动态链接、`.kys` 式的 330 条命令全量实现。

---

## 10. 预览/渲染架构：PR 逻辑里最容易被忽略的一层

PR 的时间轴求值是一个**纯函数**：

```
frame(t) = composite( for each enabled track: clipAt(t) → decode(mediaTime) )
```

它的三个推论，正好是 LiteCut v0.1 的薄弱点（SPEC §5.8：每个活动剪辑起一个 ffmpeg 进程输出 rawvideo）：

1. **拖动中的修剪必须便宜**。PR 拖边缘时节目监视器显示"新入点那一帧"，**不重新合成整条时间轴**。LiteCut 应照做：拖动中只 seek 被拖剪辑与对侧剪辑的单帧，松手才重建合成。
2. **缓存按「帧」不按「剪辑」**。滚动/滑移会改变同一时间点的内容，缓存 key 必须含 `(asset, mediaTime, w, h)`，否则拖动时拿到旧帧会"画面滞后于手柄"。
3. **合成一次，播放多次**。导出用单条 `filter_complex`（已有），预览若也走「全时间轴一次合成 + 分块缓存」，就能顺手拿到"拖动时不再每帧起进程"的性能。

**这不是 v0.2 的必做项**，但如果 A3–A5 做完后发现拖动卡顿，根因一定在这里，而不是在 WPF 渲染。

---

## 11. v0.2 建议实施顺序（每步可独立验收）

1. **内核先行**：`Transaction` + 不变量断言 + `FrameTime` 辅助（半天，无 UI）
2. **Insert / Overwrite**（含 `PasteAt(insert: true)`）← 依赖 A7 轨道目标
3. **RippleDelete + Q/W/E** ← 依赖 A1 的位移代码
4. **Roll / Slip / Slide** + 工具栏三工具（B/N/Y/U）
5. **逐帧修剪与空隙导航**
6. **源补丁 + 源预览小窗**（三点编辑最小版）
7. 回归：54 项既有测试必须全绿；新增内核测试 ≥ 20 项

### 验收用例（30fps，全部用整数 µs，可直接写成测试）

```
T1 覆盖中段    V1: [0,10s) 有 A；在 3s 处覆盖放 [3s,7s) 的 B
   期望：A 变 [0,3s)；B [3s,7s)；A 的右段 [7s,10s) 独立存在且 srcIn 已偏移

T2 插入        V1: [0,10s) 有 A；在 3s 处插入 4s 的 B
   期望：A 拆成 [0,3s) 与 [7s,14s)；序列长度 14s

T3 波纹删除    V1: A[0,5) B[5,8) C[9,12)；波纹删除 B
   期望：A[0,5) C[6,9)；C 的 srcIn 不变

T4 滚动        A[0,5) B[5,10)，在 5s 处 roll +1s
   期望：A[0,6) B[6,10)；序列长度仍 10s；B.srcIn +1s

T5 滑移        A[0,5) srcIn=2s，素材长 20s；slip +3s
   期望：A[0,5) srcIn=5s；start/dur 不变

T6 滑动        A[0,5) B[5,10) C[10,15)；slide B +1s
   期望：A[0,6) B[6,11) C[11,15)

T7 波纹修剪 Q  播放头 7s，V1: A[0,10)
   期望：A[0,7)；若其右有剪辑则左移 3s

T8 夹取        A 素材仅 6s，A[0,5) srcIn=0；trimEnd 到 8s
   期望：被夹到 6s（I3）

T9 事务        拖动 A 边界过程中触发 60 次变更；一次 Undo 回到拖动前（§7）

T10 精度       从 0 逐帧前进 300 次 = fps.FrameToUs(300) = 10_000_000µs（§1.3）
```

---

## 12. 结论

- PR 的复杂度 90% 在**流程与工具链**，10% 在**编辑代数**。LiteCut 要的是那 10%，而它恰好**不加字段、不升版本、纯 Core 层**。
- 现有模型（`StartUs/DurationUs/SourceInUs` + 固定 4 轨 + 快照撤销）**足够支撑** v0.2 全部 A 级能力。真正要改的是 `EditSession` 的方法集与「一次交互一个事务」的纪律。
- 最该先做的不是界面，是 `Transaction` + `InsertAt` + `RippleDelete`：这三个决定了用户是"在用剪辑软件"还是"在摆积木"。
- 最该抵制的诱惑是照抄界面：工作区、面板、媒体浏览器、多监视器都会把「双击秒开」这个核心卖点吃掉。
