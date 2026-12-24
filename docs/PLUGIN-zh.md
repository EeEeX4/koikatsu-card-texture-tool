# KK Card Texture Tool 0.2.7 试用版

适用于 Windows x64 原版恋活 Koikatu.exe 的捏人界面。需要 BepInEx 5、KKAPI、ExtendedSave 和 Material Editor。需要桌面版 2.0.1 或更新版本。插件调用桌面主程序的后台模式，无需手动打开软件或安装额外引擎。

## 安装和使用

1. 完整解压桌面版到固定目录。退出游戏，将轻量插件 ZIP 解压到游戏根目录。标准版包含运行时，Lite 需要 x64 .NET 10 Desktop Runtime。
2. 在捏人界面按 Ctrl+T，点「绑定主程序」，选择 KoiCardTexTool.Desktop.exe。连接成功后选择压缩档位。默认关闭自动压缩。
3. 照常保存。后台队列处理 Material Editor 内嵌贴图。看到完成提示后再分享、重新加载或退出游戏。窗口可拖动，重新打开可看近期消息。
4. 需要停止自动处理时选择关闭。此设置只对之后的保存生效。退出游戏会中断未完成任务。再次打开游戏时不会自动补跑。

## 语言 / Language

按 Ctrl+T，点击右上角语言按钮循环切换中文、English、日本語、한국어。选择立即保存至 BepInEx/config/local.kk.cardtextool.cfg 的 Maker → Language，重启游戏后沿用。历史消息保留原语言，桌面版语言独立设置。

Press Ctrl+T and click the top-right language button to cycle through Chinese, English, Japanese and Korean. The plugin saves your choice immediately.

## 绑定与菜单

- 点「绑定主程序」打开 Windows 文件选择器。也可以点「输入路径」，粘贴桌面版解压目录或主程序完整路径，点「确认绑定」。路径带双引号也可以。

- 在 F1 → KK Card Texture Tool → Maker 勾选「隐藏呼叫按钮」，立即隐藏顶部按钮。快捷键、保存压缩和确认弹窗仍生效。取消勾选即可恢复。
- 「检测连接」检查主程序的后台通信。「解除绑定」清空路径。ProgramPath 记录主程序绝对路径。未绑定、版本过旧或程序缺失时保留游戏保存的原卡。
- 旧版插件升级后需重新选择桌面主程序。请保留桌面程序同目录的 KoiCardTexTool.pipe-v1 和其余文件。桌面版 2.0.0 不支持后台模式。桌面窗口可以同时打开。

## 保留原卡

默认勾选「保留原卡」。取消勾选后，游戏照常写入卡片。每张进入处理的卡片都会在压缩前单独确认。

- 「仅保存原卡」或 Esc 会跳过本张压缩，刚写出的卡留在原路径。
- 「确认压缩，不留备份」仅授权本张。校验通过且体积减小后才替换目标，不生成常规备份。画质损失不可逆。等待确认时退出捏人界面会放弃本次处理。
- 游戏原有的覆盖保存发生在弹窗之前，弹窗无法恢复这次游戏保存前的旧卡。正常完成后清除临时副本。发生并发冲突或意外中断时可能保留救援文件。

## 桌面自定义预设

1. 在 KoiCardTexTool 桌面版用「工具箱 → 压缩预设」导出 JSON。插件也接受内嵌工具预设的 PNG。
2. 在游戏面板点「目录」，把文件放在 CardTexTool/Presets 下。已有预设文件夹也可在配置的 ProfileDirectory 填写绝对路径，重启后生效。
3. 点「刷新」，按文件名选中。随包附均衡-1024px.json，使用均衡档、长边上限 1024、JPEG 质量 88。下一次保存会读取选中的文件。请避免在排队期间修改它。
4. 通用预设只保存全局设置即可。包含指定贴图规则时，按桌面版的绑定与内容指纹匹配。出现缺失、冲突或无法唯一匹配时保留原卡。旧格式按桌面版的导入规则处理，以均衡档为基础，建议先在桌面版转存为新 JSON。批量任务只在桌面软件进行。

## 文件与恢复

- 开启保留时，有体积收益且通过检查后，插件先备份游戏刚写出的未压缩卡，再替换同一路径的卡片。备份不包含本次游戏覆盖前的旧版本。
- 原卡位于 CardTexTool/Backups。对应 .png.txt 记录原路径、时间、预设与 SHA-256。恢复时退出游戏，按记录将备份 PNG 复制回原路径。建议先另存当前版本。备份不会自动清理，保留全部备份会增加总磁盘占用。
- CardTexTool/Work 是处理暂存区。CardTexTool/TextureHashes 记录本机已压缩贴图的指纹。重新加载后命中指纹的贴图保持原样，新贴图仍可压缩。换档比较效果请从原始备份开始。外部工具压过、未记录的贴图仍可能再次有损编码。
- 同路径排队期间重复保存可能跳过新任务。检测到压缩中途原卡变化会放弃替换。无可处理贴图、无体积收益或校验失败时保持原卡。遇到错误请查看 BepInEx/LogOutput.log。
- 配置在 BepInEx/config/local.kk.cardtextool.cfg 的 Maker 分组，Preset 可选 closed、compact、balanced、quality、custom。KeepOriginal 控制备份，Shortcut 可改快捷键。卸载时退出游戏并移出插件 DLL，保留备份和记录。

## 兼容范围

仅对捏人界面的手动保存生效。未接入工作室或批量处理。自动压缩可能改变像素与分辨率。首次使用建议新建卡片验证效果。其他修改保存流程的插件、不同游戏版本和外部卡片目录需另行验证。


## 从同一仓库分别构建

Windows x64 下使用 PowerShell 7 和 .NET 10 SDK，在仓库根目录执行。桌面主程序与后台模式使用同一套压缩核心。只需构建桌面版和插件。

~~~powershell
# 桌面标准版与 Lite。无需游戏目录。
./tools/selftest.ps1
./tools/build.ps1

# 轻量插件
./tools/build-plugin.ps1 -GameRoot "D:\Games\Koikatu"
~~~

插件构建需要 .NET Framework 4 的 csc.exe 和已安装 BepInEx 5、KKAPI 的游戏目录。脚本读取 Koikatu_Data/Managed、BepInEx/core 及 BepInEx/plugins/KKAPI.dll 作为编译引用，不复制游戏程序集，不向游戏目录写入。把示例路径替换为实际目录。重复构建时使用 -OutRoot 指定新目录。

桌面产物在 dist，插件在 dist/plugins/KK_CardTexTool-0.2.7-win-x64.zip。升级时保留用户预设、备份、指纹和配置。

## 本地验证

可选用 Python 3 对桌面主程序的后台模式 执行管道测试。提供带可压缩 Material Editor 贴图的原始卡，输出使用独立目录。

~~~powershell
python -B tests/Worker/smoke_test.py --worker "dist/KoiCardTexTool-2.0.1-win-x64/KoiCardTexTool.Desktop.exe" --out "dist/worker-test" "D:\Samples\outfit.png" "D:\Samples\chara.png"
~~~

安装到独立测试游戏后，先用新卡验证默认备份和读回，再用副本分别测试取消和确认不留备份。确认桌面预设的质量、尺寸和指定贴图规则后再用于正式卡片。
