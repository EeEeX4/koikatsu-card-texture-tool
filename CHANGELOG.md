# Changelog

## 2.0.1

### English

#### Desktop 2.0.1 and Maker plugin 0.2.7 (preview)

- **New in Maker 0.2.7** — Press **Ctrl+T** and use the top-right button to switch between Chinese, English, Japanese and Korean. Your choice is saved immediately and restored on startup. If you already have desktop 2.0.1, only update the plugin.
- Compress character and outfit cards after saving in Koikatu Maker. The plugin uses the desktop app in the background. You can leave its window closed.
- Create a JSON preset in the desktop toolbox, copy it to `CardTexTool/Presets` under the game folder, then refresh the preset list in Maker. Batch processing stays in the desktop app.
- Automatic compression starts off. The plugin keeps an original by default. If you disable backups, it asks for confirmation on each save.
- Fixed the file picker failing to open in Maker. You can also paste the desktop folder or executable path. Use F1 to hide the on-screen button.

#### Installation

Download **one** Windows x64 desktop ZIP. The standard build includes the runtime. Lite requires the x64 .NET 10 Desktop Runtime. Extract the entire ZIP to a new folder.

For in-game compression, also download **KK_CardTexTool-0.2.7-win-x64.zip**. The plugin requires Koikatu, BepInEx 5, KKAPI, ExtendedSave and Material Editor. Close the game and extract the plugin ZIP into the game root. In Maker, press **Ctrl+T**, select `KoiCardTexTool.Desktop.exe` from desktop version 2.0.1 or later, then choose a compression preset. Wait for processing to finish before reloading or sharing the card.

---

### 中文

#### 桌面版 2.0.1 和 Maker 插件 0.2.7（试用版）

- **Maker 0.2.7 新增语言切换**。按 **Ctrl+T**，点击面板右上角按钮即可切换中文、英语、日语和韩语。选择立即保存，重启游戏后继续使用。已安装桌面版 2.0.1 的用户只需更新插件。
- 在《恋活》捏人界面保存人物卡或服装卡后，可以自动压缩贴图。插件会在后台调用桌面主程序，无需提前打开软件。
- 在桌面版「工具箱 → 压缩预设」中制作 JSON 预设，复制到游戏目录下的 `CardTexTool/Presets`，再在插件中刷新列表。批量压缩仍在桌面版操作。
- 自动压缩默认关闭。插件默认保留原卡，关闭备份后每次保存都会弹窗确认。
- 修复了点击「绑定主程序」不弹出文件选择窗口的问题。也可以点「输入路径」粘贴桌面版目录或主程序路径。F1 菜单可隐藏屏幕上的呼叫按钮。

#### 安装方法

Windows x64 桌面版**二选一**。标准包自带运行时，Lite 包需要安装 x64 .NET 10 Desktop Runtime。请完整解压到新目录。

需要游戏内压缩时，再下载 **KK_CardTexTool-0.2.7-win-x64.zip**。插件适用于原版恋活，需要 BepInEx 5、KKAPI、ExtendedSave 和 Material Editor。退出游戏，将插件包解压到游戏根目录。进入捏人界面按 **Ctrl+T**，绑定桌面版 2.0.1 或更高版本的 `KoiCardTexTool.Desktop.exe`，然后选择压缩预设。等压缩完成后再重新加载或分享卡片。

## 2.0.0

### 使用体验

- 桌面端迁移至 .NET 10 和 WPF。卡片队列支持封面放大、勾选、筛选、实时贴图进度、取消和单独重试未完成项。支持浅色与深色主题，以及简体中文、英语、日语、韩语。
- 增加三档体积试算。紧凑、均衡、画质优先默认自动决定每张贴图的分辨率，可在高级设置中限制长边或单独使用固定上限。
- 均衡档根据编码后的采样误差与文件大小选择贴图尺寸，增加对蕾丝、透明网格和细线的识别。细节保护可能增大文件，建议用原色、透明通道和放大差异图核对效果。
- 工具箱支持按换装组、部位和材质管理贴图，导出原图、从副本移除贴图、保存规则预设。可选择在下次启动时恢复未完成队列。

### 文件安全与稳定性

- 修正 MessagePack 二进制头长度的处理，避免覆盖贴图字典键名。压缩和移除贴图后同步更新角色卡块长度、后续偏移及总长度，避免读取器无法解析卡片。感谢 @RedDeadDepresso 提交 [PR #1](https://github.com/EeEeX4/koikatsu-card-texture-tool/pull/1) 和回归测试。
- 写出前校验贴图和引用，写入临时文件后复核内容和结构。对声明长度过大且数据完整的服装卡，可另存修复副本。已丢失的数据无法恢复。
- 改进异常文件、无权限目录、同名文件及源文件变化时的处理。命令行阻止日志覆盖输入或预设，`scan` 遇到读取失败时返回非零退出码。
- 分离卡片读写、预设匹配、贴图调度与命令行处理，改为每次任务独立配置。批量处理按估算内存安排并发，减少重复解码和编码。

### 从 1.x 升级

- 移除旧 WinForms 界面。请解压至新目录，脚本改用 `KoiCardTexTool.Desktop.exe`。标准包自带运行时，Lite 需要 x64 .NET 10 Desktop Runtime。
- 旧 JSON 和内嵌 PNG 预设可迁移部分设置，应用前请核对规则。命令行的 `compress` 和 `batch` 只有显式指定 `copyskips=1` 才会原样复制跳过的输入。
- 直接引用核心库的项目需要重新编译，自定义参数请改用 `ProcessingOptions`。

### English

The new .NET 10 WPF desktop app adds a cover gallery, three adaptive compression profiles, texture comparisons and batch retries. Card writes now validate texture references and block sizes. Thanks to @RedDeadDepresso for fixing corruption after compression or texture removal in [PR #1](https://github.com/EeEeX4/koikatsu-card-texture-tool/pull/1). Update scripts to use `KoiCardTexTool.Desktop.exe`.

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
