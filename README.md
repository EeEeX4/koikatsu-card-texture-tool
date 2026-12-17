<div align="center">
  <img src="assets/icon.png" width="104" alt="KoiCardTexTool">
</div>

# Koikatsu Card Texture Tool 2.0.0

压缩《恋活》服装卡和角色卡中内嵌的贴图。拖入卡片，核对封面，用默认的「均衡」档就能批量生成小体积副本。

[下载正式版](https://github.com/EeEeX4/koikatsu-card-texture-tool/releases/latest) · [中文入门](docs/MANUAL-zh.md) · [详细手册](docs/DESKTOP-zh.md) · [English](docs/MANUAL-en.md) · [日本語](docs/MANUAL-ja.md) · [한국어](docs/MANUAL-ko.md) · [更新日志](CHANGELOG.md)

## 下载与启动

支持 Windows 10 / 11 x64。**第一次使用建议下载标准包**。完整解压到新文件夹，双击 `KoiCardTexTool.Desktop.exe`。两种包功能相同，都包含图形界面和命令行。

| 下载 | 适合谁 |
| --- | --- |
| [标准包 · Windows x64](https://github.com/EeEeX4/koikatsu-card-texture-tool/releases/download/v2.0.0/KoiCardTexTool-2.0.0-win-x64.zip) | 内置 .NET 10 桌面运行时，解压即可使用 |
| [Lite · Windows x64](https://github.com/EeEeX4/koikatsu-card-texture-tool/releases/download/v2.0.0/KoiCardTexTool-2.0.0-win-x64-lite.zip) | 已安装 x64 .NET 10 Desktop Runtime，下载体积更小 |

从 1.x 升级时请保留原来的预设文件。用「工具箱 → 压缩预设」打开旧 JSON 或含预设的 PNG，先核对匹配结果再应用。旧脚本中的程序名需改为 `KoiCardTexTool.Desktop.exe`。

## 第一次压缩

1. **添加卡片**。拖入 PNG 卡片或文件夹。新卡默认勾选，筛选不会取消勾选。只处理搜索结果时，点击「仅选筛选结果」。
2. **选择档位**。建议先用「均衡」。想知道能省多少空间，可点击「预估三档体积」。试算会实际编码，耗时较长，可以跳过。
3. **开始压缩**。核对按钮上的张数。完成后点击「打开输出文件夹」，默认在原卡旁的 `KoiTexture-Output` 中找到新卡。请保留原卡，在游戏里确认效果。

| 档位 | 选择建议 |
| --- | --- |
| 紧凑 | 优先节省空间，适合批量整理 |
| 均衡（默认） | 结合编码误差和体积收益分配分辨率，重点保护蕾丝、网格和细线 |
| 画质优先 | 给纹理和透明边缘保留更多细节，适合近距离查看 |

三档均逐张贴图自动选择分辨率。需要限制长边时再打开「高级设置」。双击已压缩的卡片查看贴图明细，再双击贴图对照原图、透明通道和差异。对细节特别敏感的贴图可设为「原样保留」。

[详细手册](docs/DESKTOP-zh.md) 介绍批量重试、队列恢复、分组和预设、原图导出、从副本移除贴图、检查与修复。另有[早期服装卡 JPEG 实测记录](https://github.com/EeEeX4/koikatsu-card-texture-tool/blob/main/docs/GUIDE-outfit-card-JPG-compression-zh.md)。

## 命令行

在解压目录里打开 PowerShell，按需替换文件名。

```powershell
.\KoiCardTexTool.Desktop.exe check "card.png"
.\KoiCardTexTool.Desktop.exe compress "card.png" "copy.png" 0 auto 90 0
.\KoiCardTexTool.Desktop.exe extract "card.png" "textures"
.\KoiCardTexTool.Desktop.exe help
```

上面的压缩示例将两项长边上限都设为 `0`，即基本无损压缩（不缩放）。自动模式可能将适合的不透明 PNG 转为 JPEG，像素仍可能变化。更多参数见[命令行说明](docs/DESKTOP-zh.md#命令行)。

## Build

Use Windows x64, the .NET 10 SDK and PowerShell 7. Run these commands from the repository root. Both ZIPs and their SHA-256 checksums are written to `dist`. For another build, pass a fresh directory via `-OutRoot`.

```powershell
pwsh -File tools/selftest.ps1
pwsh -File tools/build.ps1
```

## 许可与致谢

本工具为非官方项目，与游戏厂商无关，不含游戏素材或用户卡片。使用前请备份。采用 [MIT 许可](LICENSE)，JPEG 最优哈夫曼表算法参考 libjpeg，详见 [NOTICE](NOTICE)。

感谢 @RedDeadDepresso 在 [PR #1](https://github.com/EeEeX4/koikatsu-card-texture-tool/pull/1) 中修复卡片写回问题并补充测试。
