Character Card Repair 1.0 | Windows x64 | Koikatsu

1. Extract the entire ZIP into a new folder. Keep backups of your cards.
2. Drag one or more character PNGs onto CharacterRepair.exe.
3. Look for NAME_repaired.png beside each original. Check it in the current
   texture tool and in game before using it. Existing files are never replaced.

This targets the "total character card data length mismatch" caused by older
compression tools. It updates header metadata only. No texture is re-encoded.
Cards with matching lengths are skipped. Missing data, corrupt dictionaries,
unsupported formats and outfit cards cannot be fixed by this utility.
For scripts: CharacterRepair.exe --no-pause "card.png"

完整解压后，把一张或多张角色卡拖到 CharacterRepair.exe 上。
修复副本保存在原卡旁，文件名以 _repaired.png 结尾，不覆盖已有文件。
只修正旧版压缩造成的角色卡长度和偏移错误，不重压贴图。
不能恢复丢失的数据、损坏的贴图字典或服装卡。请保留原卡并在游戏中核对。
