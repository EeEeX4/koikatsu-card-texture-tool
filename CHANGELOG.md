# Changelog

## Unreleased

### 均衡档细节保护 / Balanced fine-detail protection

- 均衡档对主颜色贴图采样透明度与亮度，识别密集镂空、透明细线和明暗细线。命中后提高初选分辨率，新增保护不会超过源尺寸或 2048 长边。普通轮廓、隐藏 RGB、法线和遮罩不应用这条新规则。
- 额外 25% 预算按保护后的初选贴图体积计算，复杂服装可能增大。建议先试算三档，再在压缩明细的“细节保护”列查看触发原因。识别是启发式判断，不能保证所有细线都被保留。
- Balanced samples main textures for dense transparency and fine alpha or brightness strokes. Protection may raise the baseline before the 25% upgrade allowance is calculated. Check the size preview and the Detail protection column. Compact, Quality and data-map handling are unchanged.

### 编码后误差和压缩明细 / Encoded error and texture details

- 均衡档先用缩放结果筛选颜色贴图，再从实际编码字节复核通过初筛的候选。使用预乘透明度的颜色和透明度通道采样平均绝对误差（MAE），保留源像素的结果按零误差处理。仅通过复核的提升进入原有 25% 预算分配。格式选择仍遵循原设置。
- 同一张卡的中间尺寸可复用已经解码的位图。每批最多保留 64 MiB 像素数据，按并发卡数分摊。上一尺寸的 PNG 自适应滤波有明显优势时，可对缩小的彩色候选直接打包扫描线。原图无损路径不变。
- 三个压缩页面可查看本次通过校验的卡片明细。支持切换卡片、按列排序、筛选尺寸有变化的贴图。MAE 仅用于均衡档候选评估，未测显示 —。未读取尺寸时显示 -。节省量只统计当前表格中的贴图。
- Balanced screens resized colour candidates and verifies sampled premultiplied RGBA error on encoded output before allocating the existing 25% allowance. Source pixels score zero. A bounded per-batch bitmap pool and direct PNG packing for selected downscaled candidates reduce repeated work.
- Open Texture details on any compression tab to inspect verified results by card. Sort by savings, filter resized textures and review decisions. Missing MAE means no measurement.

### 均衡档的中间分辨率 / Balanced retry resolution

- 均衡档根据初选和高分辨率候选的实际编码体积、剩余预算估算中间尺寸。低收益或尺寸接近时保留中点。每张贴图最多试一次中间尺寸，按最终编码字节数决定是否采用。25% 额外贴图预算不变。部分卡会增大。
- 中间尺寸复用首次分析的颜色和透明度信息。初选已保留源像素时跳过额外编码。日志中 choice=base、full、retry、source 分别表示初选、较大候选、中间尺寸、保留源像素。retryEdge 是计划试算的长边，saved 是相对原贴图节省的字节数。
- Balanced estimates one intermediate size using measured byte costs and the remaining allowance. Marginal gains and small size gaps retain the midpoint. Final selection uses encoded bytes within the same 25% texture allowance. Some cards may grow.
- Reuse source analysis for retries and skip further encoding when the baseline retains the original pixels. Logs include the selected option and bytes saved.

### 批量收益预览 / Batch compression preview

- 每张卡读取一次，三档使用同一份输入和设置。仅在本次单卡预览内复用匹配的贴图处理结果，最多保留 32 MiB 编码数据。均衡档继续独立判断误差和体积预算。正式压缩不使用预览缓存。
- 普通 PNG、无可用贴图或读取失败的卡不会计入节省容量。可打开“未计入明细…”检查文件路径和原因。取消或更改输入后清空试算结果。
- Each preview reads a card once and reuses matching texture results across modes, with a 32 MiB cap on retained encoded bytes per card. Balanced still evaluates its own error and byte budget. Compression never uses the preview cache.
- Only cards that finish all three modes count toward savings. Open “Excluded files…” to review paths and reasons. Cancelling or changing input clears results.

### 三档收益预览 / Compression preview

- 压缩首页可对一张或全部输入卡试算极致压缩、均衡模式和画质优先，比较输出大小、节省容量与比例。试算会实际编码并校验贴图，不写入输出。点击“应用所选档位”后仍需开始压缩。
- Compare all three modes on one card or the full input list. Preview encodes and verifies textures without writing cards. Apply the chosen mode and start compression separately.
- 均衡档复用解码与初选缩放结果，跳过未改善误差的中间尺寸编码。在原有 25% 预算内，联合比较已试算的尺寸组合。超过 128 张候选贴图或 2048 个保留状态时沿用原有收益率分配。
- Balanced reuses decoded and resized images and skips encoding unsuccessful retries. It compares combinations of measured sizes within the same 25% allowance. Above 128 candidates or 2048 retained states the previous gain-per-byte allocation is used.

### 均衡档体积预算 / Balanced texture budget

- 均衡档先测量初选尺寸的编码体积。每张卡允许额外使用参与处理的基础贴图字节数的 25%，明确保留的贴图不计入。按预计颜色误差降幅与实际新增字节数之比优先分配。未入选时，若仍有预算，再试初选和候选之间的中间尺寸。相同收益率按原贴图顺序处理。额外编码可能增加耗时和峰值内存。预算仅作用于贴图数据，不限制整个文件大小。
- Balanced reserves up to 25% of the initial encoded texture bytes for resolution upgrades per card, excluding explicit keep entries. It ranks estimated colour error reduction per additional encoded byte, breaking ties in source order. If space remains, rejected upgrades compete again at an intermediate size. This can increase runtime and memory use. The allowance applies to texture payloads only.

### 均衡档误差复核 / Balanced resolution check

- 均衡档在编码前对缩小后的图像分层采样。颜色按预乘透明度计算，法线等数据贴图保留初选尺寸。平均绝对误差达到 2（量程 0–255）时，额外试算一次，颜色长边尝试加倍。试算长边最多 2048 像素且不超过原图。误差同时降低至少 0.5 和 14% 才采用。此上限只适用于额外试算。固定尺寸、极致和画质优先策略保持不变。
- Balanced samples resized pixels before encoding, using premultiplied colour, leaving data maps at their initial size. For MAE ≥ 2 on a 0–255 scale, one trial doubles the colour edge, capped at 2048 and source size. The trial must improve MAE by at least 0.5 and 14%. Other presets are unchanged.

### 自适应分辨率 / Adaptive resolution

- 压缩首页提供极致压缩、均衡模式和画质优先。默认关闭。compress 和 batch 可用 `adaptive=compact|balanced|quality`，旧参数 `1` 对应画质优先，`0` 关闭。启用后尺寸上限作为基准。极致压缩对密集透明边缘提高至 1.5 倍，均衡模式初选可提高至 2 倍，画质优先可提高至 4 倍。均衡和画质优先还可为高压缩率 PNG 保留原尺寸。严格限尺寸时请同时关闭自适应与独占保护。
- Select a preset on the compression tab or pass `adaptive=compact|balanced|quality` to compress or batch. Off by default. Legacy 1 selects quality and 0 disables adaptation. Compact allows 1.5× for frequent alpha edges, balanced initially allows 2× and quality allows 4×. Balanced and quality can also keep highly compressible PNGs at source resolution. Disable both adaptive and exclusive protection for strict limits.

### 批量内存与降噪 / Batch memory and denoising

- 界面和命令行批量压缩会根据可用内存与卡片大小调整并发。jobs 和 texjobs 仍是上限。单张超大卡会单独处理，仍需足够内存。
- 可选的保边降噪复用三个浮点缓冲区，默认设置不变。
- GUI and CLI batch compression adjust concurrency to available memory and card size. jobs and texjobs remain upper bounds. Oversized cards run alone and still require enough memory.
- Optional guided denoising reuses three floating-point buffers. Defaults are unchanged.

### 图像内存与单卡检查 / Image memory and card inspection

- 直接从卡片中的贴图范围解码 PNG 和 JPEG，减少 PNG 重压缩时的临时副本。明确指定 JPEG 时跳过不需要的 PNG 编码。解码计时现包含图片加载。
- 在压缩页点击“检查卡片…”，选择或拖入一张 PNG。仅当服装卡符合长度修复条件时才能另存新文件，保存前会重新检查原卡。
- Decode PNG and JPEG textures from their ranges in the card and reduce temporary PNG buffers. Skip unused PNG encoding for explicit JPEG output. Decode timing now includes image loading.
- Choose or drop one PNG in the card inspector on the compression tab. Eligible coordinate cards are checked again before saving a length correction to a new file.

### 大卡压缩与旧卡检查 / Streaming and diagnostics

- 压缩时分段写入临时文件，逐段比对并重新解析通过后才替换目标。贴图规则、编码和调度分别处理。
- 新增只读检查命令 `check`。`repair-length` 仅在确认服装卡 KKEx v3 声明过长且实际数据通过结构检查时另存新副本。不会覆盖已有文件或恢复缺失的数据。
- Stream compressed cards to a temporary file, compare the bytes and reparse the result before replacing the destination. Separate texture rules, encoding and scheduling.
- Use `check` to inspect a card. Use `repair-length` to save a new copy of a supported coordinate card with an overstated KKEx v3 length. This cannot recover missing data or overwrite an existing file.

### 任务隔离与兼容性 / Processing and compatibility

- 按批次固定压缩选项，三个页面可分别取消。修正并行处理时的贴图统计与取消后的结果汇总。
- 卡片、贴图及 PNG 行滤波共用任务并发预算。命令行压缩和批处理支持 `texjobs=N`，优先于 `KOITEX_TEXJOBS`。并发参数为上限，实际值受处理器和内存估算限制。
- 仅处理已验证的 KKEx v3，拒绝改写块表有空隙或数据长度异常的卡片。

- Freeze processing settings per run and handle cancellation separately on each page. Correct per-card metrics and batch results after cancellation.
- Share a worker budget across cards, textures and PNG filtering. For compress and batch, `texjobs=N` takes precedence over `KOITEX_TEXJOBS`. Worker counts are upper bounds subject to CPU and estimated memory limits.
- Reject unsupported KKEx versions and inconsistent block layouts before rewriting a card.

### 卡片写回与数据保护 / Card integrity

- 感谢 @RedDeadDepresso 在 [#1](https://github.com/EeEeX4/koikatsu-card-texture-tool/pull/1) 修复了短二进制头破坏贴图字典键名的问题，并同步了人物卡块表长度。
- 压缩和删除按插件定位 MaterialEditor，更新人物卡块表或服装卡 KKEx 长度。无法确认结构时停止写入。旧版损坏的卡请从原始备份重新处理。
- 压缩默认拒绝覆盖输入卡，先校验再替换目标。修复取消、共享规则及单贴图预设丢失放大选项的问题。平铺导出文件名加上来源卡名。

- Thanks to @RedDeadDepresso for fixing short binary headers and character card block lengths in [#1](https://github.com/EeEeX4/koikatsu-card-texture-tool/pull/1).
- Compression and deletion target MaterialEditor within KKEx and update character or coordinate lengths. Unrecognized layouts are rejected. Reprocess damaged cards from an untouched backup.
- Compression protects the source and verifies output before replacement. Fixed cancellation and upscaling overrides. Flat exports include the source card name.

## 1.2.0

**新功能：贴图导出 / 用途识别 / 删除贴图**

- **批量提取贴图**：新命令 `extract`，以及第 2/3 页的「导出选中… / 导出全部…」；第 1 页新增「导出贴图…」，支持单卡或整个文件夹（按「包含子文件夹」递归）批量导出。默认保持原格式（PNG/JPEG/HDR/EXR），按卡分目录，并生成 `manifest.csv`（TexID、类型、用途、尺寸、字节、槽位、材质、属性、文件）
- **全选**：第 2/3 页贴图明细新增「全选」按钮，方便一次导出或删除整卡贴图
- **导出同名处理**：第 2/3 页的「导出选中/全部」会直接覆盖同名贴图；第 1 页的文件夹导出按「覆盖同名」复选框决定，未勾选时跳过并在结果里说明原因
- **用途识别**：每张贴图标为「衣服 / 饰品 / 身体 / 未引用」，贴图明细表新增「用途」列；`purpose=clothes|accessory|body|referenced|orphan` 可只导出某一类
- **删除选中贴图**：明细表支持 Ctrl/Shift 多选；右键或「删除选中…」打开确认框。物理删除 `TextureDictionary` 条目并清理 `MaterialTexturePropertyList` 引用，另存新卡（默认不覆盖原卡）
- 命令行新增 `delete <in> <out> texids=6,7` 与 `texids=orphans`
- 删除不重编号 TexID（MaterialEditor 加载时会自行整理）；人物卡里被多套换装共用的贴图会清理全部引用
- 写出前自动复检：被删 TexID 不残留、无新增悬空引用、PNG 结构完整

## 1.0.1

**修复：材质栏里的文字不跟着界面语言变**

「单服装卡细分压缩」页的部位表里，**材质**一列显示的是卡片里存的材质名（例如「吊带」「翅膀」「珠宝」）。
它们本来就会走翻译流程，但词典里一个都没收录，所以在英文 / 日文 / 韩文界面下一直显示中文。

- 补了 **51 个材质名词条**（上衣 / 内裤 / 胸罩 / 吊带 / 皮带 / 腿环 / 缎带 / 蝴蝶结 / 蕾丝边 / 翅膀 / 头纱 / 高跟鞋 / 金属 / 珠宝 / 首饰 / 服1~服6 …），每个都配英 / 日 / 韩
- 另外补了表格里「…共用」这类尾巴（英文界面原本会显示「共用」）
- 卡片作者自造的材质名仍然原样显示（翻不出来保持原样，不会乱改）

**验证**：拿一张真实卡片跑「界面残留中文」检测 —— 英文界面下残留从 **18 条降到 2 条**，
剩下 2 条是语言下拉里各语言的名字（中文 / 日本語 故意用各自语言显示）。
词条总数 611 / 韩语 610，缺 0；界面自检 37 场景全通过；压缩产物回归不变。

## 1.0 — 首次公开发布 / first public release

首个公开版本，包含此前所有内部迭代的成果。

**核心能力**

- 三种模式：批量压缩（整卡 / 文件夹）、单服装卡细分压缩（按部位）、单张人物卡压缩（按组·部位）
- 贴图类型分别设置「处理方式」与「最大边」；可一键统一，也可逐类、逐部位、逐张指定
- 预设：调好一张卡后导出，套用到同款服装的其它卡（按「部位|材质|属性」签名匹配）

**压缩与画质**

- 无损再压缩：PNG 自适应滤波 + 灰度降 2 通道、JPEG 最优哈夫曼表（像素完全不变）
- 面积平均降采样（数据贴图）+ 边缘感知锐化（对比度自适应 / USM 可选）
- 独占贴图保护：只被一个部位引用的贴图不跟着降分辨率
- 支持 Radiance HDR 环境反射贴图、8192px 贴图、Alpha 遮罩、彩色掩罩

**界面**

- 四种界面语言：中文 / English / 日本語 / 한국어（含气泡提示）
- 浅色（纯白）/ 深色主题：自绘页签、自绘滑块、扁平按钮、深色标题栏与滚动条
- 四个表格的列宽可拖动、可记住、可恢复默认；贴图可弹出独立窗口放大查看

**命令行**

- `scan` / `parts` / `preset` / `compress` / `batch`，完整参数见 `KoiCardTexTool.exe help`

**工程**

- .NET 8 + WinForms，无 NuGet 依赖，无捆绑第三方二进制
- `tools/build.ps1` 构建、`tools/selftest.ps1` 自检（26 项：结构读取、界面、语言切换、端到端压缩）
