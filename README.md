<div align="center">
  <img src="assets/icon.png" width="128" alt="icon">

  # Koikatsu Card Texture Tool

  **Compress the textures inside Koikatsu coordinate / chara cards.**
  恋活（コイカツ）衣装カード・キャラカードのテクスチャを圧縮するツール。
  코이카츠 의상 카드 / 캐릭터 카드의 텍스처를 압축하는 도구.

  [![build](https://github.com/EeEeX4/koikatsu-card-texture-tool/actions/workflows/build.yml/badge.svg)](../../actions)
  ![platform](https://img.shields.io/badge/platform-Windows%2010%2F11-blue)
  ![.NET](https://img.shields.io/badge/.NET-10-512BD4)
  ![license](https://img.shields.io/badge/license-MIT-green)

  [中文](#中文) · [English](#english) · [日本語](#日本語) · [한국어](#한국어)
</div>

## 中文

[桌面版使用与构建说明](docs/DESKTOP-zh.md) · [发布记录](../../releases) · [服装卡贴图压缩实测](docs/GUIDE-outfit-card-JPG-compression-zh.md)

解压完整的 Windows x64 包，运行 `KoiCardTexTool.Desktop.exe`。标准包自带运行时，lite 包需要安装 x64 .NET 10 Desktop Runtime。2.0 采用 .NET 10 和 WPF，右上角可切换简体中文、英语、日语和韩语。

1. 将角色卡、服装卡或整个文件夹拖入首页。通过封面核对卡片，按需预估三档体积。
2. 默认「均衡」自动分析贴图并选择分辨率。选择「紧凑」可优先减小体积，「画质优先」倾向于保留细节。核对勾选张数后点击「开始压缩」。
3. 查看完成报告，点击「打开输出文件夹」。桌面版默认保留原卡，在旁边的 KoiTexture-Output 目录生成新卡。请备份并在游戏里核对效果。

点击「封面」分页浏览，点击缩略图可放大。新卡默认勾选，搜索和筛选不会改变勾选。只想处理匹配项时，点击「仅选筛选结果」。进度栏显示当前卡片、贴图处理进度和已用时间。失败或取消后，可在报告中单独重试未完成项。

「高级设置」可调整尺寸、JPEG 质量和保存位置，并可启用未完成队列恢复。「工具箱」提供换装分组、逐张规则、压缩预设、批量导出、从副本移除贴图、服装卡长度修复和画质对照。旧 JSON 与内嵌 PNG 预设可预览并迁移部分设置。

### 命令行

```bat
KoiCardTexTool.Desktop.exe scan     card.png                     :: 看卡片里有哪些贴图
KoiCardTexTool.Desktop.exe parts    card.png                     :: 列出每个部位的贴图
KoiCardTexTool.Desktop.exe compress in.png out.png 1024          :: 压一张（最大边 1024）
KoiCardTexTool.Desktop.exe compress in.png out.png 0             :: 基本无损压缩（不缩放）
KoiCardTexTool.Desktop.exe batch    D:\cards D:\out 1024 auto 90 :: 批量
KoiCardTexTool.Desktop.exe batch    D:\cards preset=my.json      :: 套用预设批量
KoiCardTexTool.Desktop.exe extract  card.png D:\tex              :: 导出贴图 + manifest.csv
KoiCardTexTool.Desktop.exe extract  D:\cards purpose=clothes     :: 只导衣服贴图（accessory / body / orphan 同理）
KoiCardTexTool.Desktop.exe delete   in.png out.png texids=6,7    :: 删除贴图并另存新卡（texids=orphans 删未引用）
KoiCardTexTool.Desktop.exe help                                  :: 完整参数
```

### 构建与测试

Windows、.NET 10 SDK、PowerShell 7。打包结果位于 dist 目录。

```powershell
pwsh -File tools/selftest.ps1
pwsh -File tools/build.ps1
```

### 免责声明

本工具是**非官方**的第三方工具，与游戏厂商无任何关联。仓库内**不含**任何游戏素材、模型或他人卡片。使用者需自行拥有游戏，修改卡片的风险自负。

### 许可

[MIT](LICENSE)。其中 JPEG 最优哈夫曼表的实现参考了 **libjpeg**（IJG 许可）的算法，见 [NOTICE](NOTICE)。

---

## English

Extract the complete Windows x64 archive and launch `KoiCardTexTool.Desktop.exe`. Drop PNG cards or folders onto the window, choose **Balanced** and click **Compress**. New cards are checked by default. Filters only change what you see. Click **Only matches** to process just the filtered cards. The desktop app saves new files under KoiTexture-Output by default. Keep the originals and check the results in game. Use the top-right menu to switch between Simplified Chinese, English, Japanese and Korean. The cover gallery supports keyboard navigation in enlarged view. You can retry unfinished cards from the report. The lite package requires the x64 .NET 10 Desktop Runtime.

## 日本語

Windows x64 用の ZIP をすべて展開し、`KoiCardTexTool.Desktop.exe` を起動します。PNG カードやフォルダーをドラッグし、**バランス** を選んで **圧縮開始** を押します。絞り込みだけでは選択は変わりません。表示対象だけを処理するには「結果のみ選択」を押します。標準の保存先は元カードの横の KoiTexture-Output です。元ファイルを保管し、ゲーム内で仕上がりを確認してください。右上で簡体字中国語、英語、日本語、韓国語を選べます。表紙を拡大して閲覧でき、処理結果から未完了のカードを再試行できます。

## 한국어

Windows x64 ZIP 파일 전체를 압축 해제한 뒤 `KoiCardTexTool.Desktop.exe` 를 실행합니다. PNG 카드나 폴더를 끌어다 놓고 **균형**을 선택한 다음 **압축 시작**을 누릅니다. 필터를 변경해도 체크한 항목은 유지됩니다. 필터 결과만 처리하려면 ‘결과만 선택’을 누르세요. 기본 저장 위치는 원본 옆의 KoiTexture-Output 폴더입니다. 원본을 보관하고 게임에서 결과를 확인하세요. 오른쪽 위에서 중국어 간체, 영어, 일본어, 한국어를 선택할 수 있습니다. 표지를 확대해서 보고 결과 화면에서 미완료 카드만 다시 시도할 수 있습니다.
