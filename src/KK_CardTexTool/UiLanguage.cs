using BepInEx.Configuration;

namespace KKCardTexTool
{
    internal static class UiLanguage
    {
        public enum Locale { Chinese, English, Japanese, Korean }
        private static ConfigEntry<Locale> entry;
        private static volatile Locale current;

        internal static void Init(ConfigFile config)
        {
            entry = config.Bind("Maker", "Language", Locale.Chinese, "插件语言 / Plugin language / 言語 / 언어");
            current = entry.Value;
            entry.SettingChanged += delegate { current = entry.Value; };
        }

        internal static string Caption
        {
            get { return Text("中文 / EN", "English / JP", "日本語 / KR", "한국어 / 中"); }
        }

        internal static void Next()
        {
            entry.Value = (Locale)(((int)current + 1) % 4);
            if (!entry.ConfigFile.SaveOnConfigSet) entry.ConfigFile.Save();
        }

        internal static string Text(string zh, string en, string ja, string ko)
        {
            switch (current)
            {
                case Locale.English: return en;
                case Locale.Japanese: return ja;
                case Locale.Korean: return ko;
                default: return zh;
            }
        }

        internal static string SkipReason(string reason)
        {
            switch (reason)
            {
                case "全部贴图均已处理，已保留原卡": return Text("全部贴图均已处理，已保留原卡", "Already processed. Original kept.", "処理済み。元カードを保持。", "이미 처리됨. 원본 유지");
                case "卡片没有可压缩的 MaterialEditor 贴图": return Text("卡片没有可压缩的 MaterialEditor 贴图", "No compressible MaterialEditor textures", "圧縮対象なし", "압축할 텍스처 없음");
                case "压缩后没有体积收益，已保留原卡": return Text("压缩后没有体积收益，已保留原卡", "No reduction. Original kept.", "縮小なし。元カードを保持。", "용량 변화 없음. 원본 유지");
                default: return reason;
            }
        }
    }
}
