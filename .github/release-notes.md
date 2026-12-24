## English

### Desktop 2.0.1 and Maker plugin 0.2.7 (preview)

- **New in Maker 0.2.7** — Press **Ctrl+T** and use the top-right button to switch between Chinese, English, Japanese and Korean. Your choice is saved immediately and restored on startup. If you already have desktop 2.0.1, only update the plugin.
- Compress character and outfit cards after saving in Koikatu Maker. The plugin uses the desktop app in the background. You can leave its window closed.
- Create a JSON preset in the desktop toolbox, copy it to `CardTexTool/Presets` under the game folder, then refresh the preset list in Maker. Batch processing stays in the desktop app.
- Automatic compression starts off. The plugin keeps an original by default. If you disable backups, it asks for confirmation on each save.
- Fixed the file picker failing to open in Maker. You can also paste the desktop folder or executable path. Use F1 to hide the on-screen button.

### Installation

Download **one** Windows x64 desktop ZIP. The standard build includes the runtime. Lite requires the x64 .NET 10 Desktop Runtime. Extract the entire ZIP to a new folder.

For in-game compression, also download **KK_CardTexTool-0.2.7-win-x64.zip**. The plugin requires Koikatu, BepInEx 5, KKAPI, ExtendedSave and Material Editor. Close the game and extract the plugin ZIP into the game root. In Maker, press **Ctrl+T**, select `KoiCardTexTool.Desktop.exe` from desktop version 2.0.1 or later, then choose a compression preset. Wait for processing to finish before reloading or sharing the card.

---

## 中文

### 桌面版 2.0.1 和 Maker 插件 0.2.7（试用版）

- **Maker 0.2.7 新增语言切换**。按 **Ctrl+T**，点击面板右上角按钮即可切换中文、英语、日语和韩语。选择立即保存，重启游戏后继续使用。已安装桌面版 2.0.1 的用户只需更新插件。
- 在《恋活》捏人界面保存人物卡或服装卡后，可以自动压缩贴图。插件会在后台调用桌面主程序，无需提前打开软件。
- 在桌面版「工具箱 → 压缩预设」中制作 JSON 预设，复制到游戏目录下的 `CardTexTool/Presets`，再在插件中刷新列表。批量压缩仍在桌面版操作。
- 自动压缩默认关闭。插件默认保留原卡，关闭备份后每次保存都会弹窗确认。
- 修复了点击「绑定主程序」不弹出文件选择窗口的问题。也可以点「输入路径」粘贴桌面版目录或主程序路径。F1 菜单可隐藏屏幕上的呼叫按钮。

### 安装方法

Windows x64 桌面版**二选一**。标准包自带运行时，Lite 包需要安装 x64 .NET 10 Desktop Runtime。请完整解压到新目录。

需要游戏内压缩时，再下载 **KK_CardTexTool-0.2.7-win-x64.zip**。插件适用于原版恋活，需要 BepInEx 5、KKAPI、ExtendedSave 和 Material Editor。退出游戏，将插件包解压到游戏根目录。进入捏人界面按 **Ctrl+T**，绑定桌面版 2.0.1 或更高版本的 `KoiCardTexTool.Desktop.exe`，然后选择压缩预设。等压缩完成后再重新加载或分享卡片。
