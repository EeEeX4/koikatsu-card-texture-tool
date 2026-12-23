# KoiCardTexTool 2.0.1 · Quick start

The optional Maker plugin is packaged separately. Export a JSON preset to CardTexTool/Presets in the game folder, press Ctrl+T and refresh. Batch jobs stay in the desktop app. [Maker (中文)](PLUGIN-zh.md)

Compress textures embedded in Koikatsu character and outfit cards. Use a card PNG with embedded data. A screenshot has no card data.

## Make your first copy

1. [Download the Windows x64 ZIP](https://github.com/EeEeX4/koikatsu-card-texture-tool/releases/latest). Choose the standard build for a bundled runtime. Lite requires the x64 .NET 10 Desktop Runtime. Extract everything to a new folder and launch `KoiCardTexTool.Desktop.exe`. Select English at the top right.
2. Drop one card onto the queue. Start with **Balanced** and click **Compress**. **Estimate sizes** runs trial encodes for all three profiles without writing a card.
3. Click **Open output folder**. By default a copy ending in `_compressed` appears in `KoiTexture-Output` next to the original. Keep the original and check the copy in game.

## Check the details

Double-click a completed card and then a texture. Drag the divider, zoom with the wheel and inspect the alpha channel around lace. Try **Quality** on the original if fine lines are blurred. For a particular texture, set **Keep original** in the texture editor and apply the rule. Choose **Compact** to favour smaller files. All three profiles choose resolution per texture. Set a longest-edge limit in Advanced only if needed.

## Process a folder

- New cards are checked automatically. Filters can hide checked cards. Choose **Only matches** to restrict the job to the filtered results, then verify the count on the button.
- Leave input files in place until processing finishes. Cancellation keeps completed copies. Use **Retry unfinished cards** to skip successes. You can enable queue recovery in Advanced before closing.
- **Tools** includes texture export, copy-only removal, checks and presets. Repair is limited to certain outfit cards with incorrect length metadata. Missing data cannot be restored.
- Upgrading from 1.x? Open your old JSON or preset PNG and review matching rules before applying. Only some settings migrate. Scripts now use `KoiCardTexTool.Desktop.exe help`. Some diagnostics and command-line messages are in Chinese.

[README](../README.md) · [Changelog](../CHANGELOG.md)
