# KoiCardTexTool 2.0 预览版

## 开始使用

解压整个压缩包，在 Windows x64 上打开 `KoiCardTexTool.Desktop.exe`。标准版内置 .NET 10 桌面运行时。名称含 lite 的包需另装 x64 .NET 10 Desktop Runtime。

1. 将 PNG 服装卡、角色卡或文件夹拖入窗口。默认递归扫描并去重。扫描会跳过 KoiTexture-Output 和自选输出目录，可单独拖入其中的文件。
2. 可先点「检查全部」核对卡片结构与引用。点击队列行查看详细结果。普通 PNG 也可以加入队列，检查时会给出失败原因。
3. 默认选用均衡档、基准长边 512 px、JPEG 质量 90，独占贴图保护默认关闭。自适应模式可能为细节保留更大的尺寸。「固定上限」关闭自适应。试算三档会实际编码并统计预计体积，切换档位可沿用统计值，修改参数后需要重新试算。
4. 「压缩全部」处理队列中的所有卡片，跳过试算也能直接使用。任务可取消，已经成功写出的文件会保留。请在任务期间保留输入文件并避免修改。
5. 默认输出到原卡旁的 `KoiTexture-Output` 文件夹，文件名加 `_compressed`。写出后先校验再发布，遇到同名文件自动编号。请保留原卡，检查效果后再使用新卡。
6. 双击已压缩的队列行打开贴图明细。双击贴图按 TexID 对照，拖动分隔线、滚轮缩放，可切换原色、透明通道和放大四倍的差异图。差异图会对齐原图尺寸，展示 RGBA 各通道绝对差值的最大值。顶部「画质对照」也能手动选择两张卡，建议使用同一来源。

## 经典功能

右上角「经典界面」会在独立进程中打开所选原卡。按部位规则、预设、角色卡精细管理、提取、删除、修复与多语言界面仍在经典入口中使用。详见 docs 下的经典版手册。两套界面不共享队列或实时设置。WPF 界面目前为简体中文，重启不会恢复上次任务。

原命令行由同一个 EXE 提供。在 PowerShell 中使用以下命令。

```powershell
.\KoiCardTexTool.Desktop.exe --classic
.\KoiCardTexTool.Desktop.exe help
.\KoiCardTexTool.Desktop.exe check "卡片.png"
```

## 从源码构建

在 Windows 仓库根目录使用 .NET 10 SDK 和 PowerShell 7。原 .NET 8 WinForms 工程和构建脚本仍可独立使用。

```powershell
dotnet run --project src/KoiCardTexTool.Desktop
dotnet run --project tests/KoiCardTexTool.Desktop.Tests -c Release
dotnet run --project tests/KoiCardTexTool.Desktop.Tests -c Release -- "服装卡.png" "角色卡.png"
pwsh -File tools/build-desktop.ps1
pwsh -File tools/build-desktop.ps1 -Lite
```

不带参数的测试会生成一张临时测试卡。传入卡片时只操作临时副本。测试覆盖三档试算与写出一致性、校验、取消、同名保护、WPF 离屏布局、贴图对照和经典窗口初始化。打包脚本输出到 dist，重复构建可使用 `-OutRoot` 指定新的输出目录。

WPF 的 WorkspaceViewModel 管理队列与异步命令，CompareViewModel 管理对照图。EngineService 将参数传给现有压缩核心。Compatibility 工程以源码链接方式复用原核心、命令行与经典窗口，两个桌面入口共同使用一份压缩算法。
