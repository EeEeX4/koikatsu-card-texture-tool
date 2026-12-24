using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using ChaCustom;
using HarmonyLib;
using KKAPI.Maker;
using UnityEngine;

namespace KKCardTexTool
{
    [BepInPlugin(Id, "KK Card Texture Tool", "0.2.7")]
    [BepInProcess("Koikatu.exe")]
    [BepInDependency(KKAPI.KoikatuAPI.GUID)]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal const string Id = "local.kk.cardtextool";
        private static Plugin instance;
        private ConfigEntry<string> preset, profile, folder;
        private ConfigEntry<bool> backup;
        private ConfigEntry<KeyboardShortcut> shortcut;
        private string[] profiles = new string[0];
        private bool choosing;
        private Vector2 profileScroll;
        private string promptFile;
        private float promptStart;
        private string Folder { get { return String.IsNullOrEmpty(folder.Value) ?
            Path.Combine(Path.Combine(Paths.GameRootPath, "CardTexTool"), "Presets") : Path.GetFullPath(folder.Value); } }

        private void RefreshProfiles()
        {
            profiles = new string[0];
            try
            {
                if (String.IsNullOrEmpty(folder.Value)) Directory.CreateDirectory(Folder);
                List<string> list = new List<string>();
                foreach (string file in Directory.GetFiles(Folder))
                {
                    string ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext == ".json" || ext == ".png") list.Add(Path.GetFileName(file));
                }
                list.Sort(StringComparer.OrdinalIgnoreCase);
                profiles = list.ToArray();
            }
            catch (Exception ex) { AddMessage(UiLanguage.Text("读取预设目录失败 ", "Cannot read folder · ", "読込失敗 · ", "폴더 읽기 실패 · ") + ex.Message); }
        }
        private void OpenFolder()
        {
            try { System.Diagnostics.Process.Start("explorer.exe", "\"" + Folder + "\""); }
            catch (Exception ex) { AddMessage(UiLanguage.Text("请手动打开预设目录 ", "Open the folder manually · ", "手動でフォルダを開いてください · ", "폴더를 직접 여세요 · ") + ex.Message); }
        }
        private ConfigEntry<string> program;
        private ConfigEntry<bool> hideButton;
        private string engineStatus = "";
        private volatile bool picking;
        private volatile string picked;
        private volatile string pickerError;
        private Client client;

        private void RefreshEngine()
        {
            client.SelectedProgram = program.Value;
            Binding.Resolve(program.Value, out engineStatus);
        }

        private void SetBinding(string file)
        {
            if (!String.IsNullOrEmpty(file) && !Binding.Valid(file))
            {
                AddMessage(UiLanguage.Text("请选择完整解压的桌面版 2.0.1 或更新版本中的 KoiCardTexTool.Desktop.exe。", "Select KoiCardTexTool.Desktop.exe from a fully extracted desktop build (2.0.1+).", "展開済みの 2.0.1 以降の KoiCardTexTool.Desktop.exe を選択してください。", "압축을 푼 2.0.1 이상에서 KoiCardTexTool.Desktop.exe를 선택하세요."));
                return;
            }
            program.Value = file;
            RefreshEngine();
            choosing = false;
            AddMessage(engineStatus);
            client.CheckEngine();
        }

        private bool editingPath;
        private string pathInput = "";

        private void Browse()
        {
            if (picking) return;
            try
            {
                choosing = editingPath = false;
                IntPtr owner = Binding.GetActiveWindow();
                string initial = Binding.Valid(program.Value) ? Path.GetDirectoryName(program.Value) : Paths.GameRootPath;
                var thread = new System.Threading.Thread(new System.Threading.ThreadStart(delegate {
                    try { picked = Binding.Pick(owner, initial); }
                    catch (Exception ex) { pickerError = ex.Message; }
                    finally { picking = false; }
                }));
                thread.IsBackground = true;
                picking = true;
                thread.Start();
            }
            catch (Exception ex) { picking = false; pickerError = ex.Message; }
        }

        private void ApplyPath()
        {
            try
            {
                string file = pathInput.Trim().Trim('"').Trim();
                if (Directory.Exists(file)) file = Path.Combine(file, Binding.Desktop);
                if (!Binding.Valid(file))
                {
                    AddMessage(UiLanguage.Text("路径无效，请指定桌面版 2.0.1 或更新版本的主程序。", "Invalid path. Select desktop 2.0.1 or later.", "パスが無効です。2.0.1 以降を指定してください。", "경로 오류. 2.0.1 이상을 선택하세요."));
                    return;
                }
                editingPath = false;
                SetBinding(Path.GetFullPath(file));
            }
            catch (Exception) { AddMessage(UiLanguage.Text("路径无效，请核对后重试。", "Check the path and try again.", "パスを確認してください。", "경로를 확인하세요.")); }
        }

        private Harmony harmony;
        private bool ready;
        private bool visible;
        private Rect window = new Rect(-1, 48, 430, 412);
        private Vector2 scroll;
        private string toast;
        private float toastUntil;
        private Font font;
        private readonly List<string> messages = new List<string>();
        private static readonly string[] Values = { "closed", "compact", "balanced", "quality" };
        private static string ModeLabel(int index)
        {
            switch (index)
            {
                case 0: return UiLanguage.Text("关闭", "Off", "オフ", "끄기");
                case 1: return UiLanguage.Text("紧凑", "Compact", "軽量", "용량 우선");
                case 2: return UiLanguage.Text("均衡", "Balanced", "標準", "균형");
                default: return UiLanguage.Text("画质优先", "Quality", "高画質", "화질 우선");
            }
        }

        internal static bool Active
        {
            get
            {
                return instance != null && instance.ready && instance.client != null &&
                    instance.preset != null && (instance.preset.Value == "compact" ||
                    instance.preset.Value == "balanced" || instance.preset.Value == "quality" || instance.preset.Value == "custom") &&
                    MakerAPI.InsideAndLoaded;
            }
        }

        private void Awake()
        {
            instance = this;
            UiLanguage.Init(Config);
            preset = Config.Bind("Maker", "Preset", "closed",
                "closed、compact、balanced、quality、custom。关闭时不会处理保存的卡片。");
            hideButton = Config.Bind("Maker", "隐藏呼叫按钮", false,
                "隐藏捏人界面顶部的卡片压缩按钮。仍可用快捷键打开面板，默认 Ctrl+T。");
            backup = Config.Bind("Maker", "KeepOriginal", true, "保留本次保存的未压缩卡。关闭后每张卡需要确认。");
            profile = Config.Bind("Maker", "Profile", "", "桌面预设文件名");
            folder = Config.Bind("Maker", "ProfileDirectory", "", "桌面预设目录绝对路径，留空使用 CardTexTool/Presets");
            shortcut = Config.Bind("Maker", "Shortcut", new KeyboardShortcut(KeyCode.T, KeyCode.LeftControl), "显示或隐藏压缩面板");
            RefreshProfiles();
            if (preset.Value != "custom" && Array.IndexOf(Values, preset.Value) < 0) preset.Value = "closed";
            try
            {
                string dir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
                program = Config.Bind("Maker", "ProgramPath", "", "桌面主程序 KoiCardTexTool.Desktop.exe 的完整路径，留空时不压缩。");
                client = new Client(dir);
                RefreshEngine();
                harmony = new Harmony(Id);
                SaveCapture.Install(harmony);
                ready = true;
                AddMessage(Binding.Valid(program.Value) ? UiLanguage.Text("已就绪。选择模式后，保存人物或服装卡即可处理。", "Ready. Select a mode and save a character or outfit card.", "モードを選び、キャラまたは衣装カードを保存してください。", "모드를 선택하고 캐릭터 또는 의상 카드를 저장하세요.") : engineStatus);
            }
            catch (Exception ex)
            {
                if (harmony != null) harmony.UnpatchSelf();
                AddMessage(UiLanguage.Text("初始化失败，保存捕获已停用。", "Startup failed. Save hook disabled.", "初期化失敗。保存の検出は無効です。", "초기화 실패. 저장 감지가 꺼졌습니다."));
                Logger.LogError(ex);
            }
            MakerAPI.MakerExiting += OnMakerExiting;
            Logger.LogInfo("配置文件 " + Id + ".cfg");
        }

        private void OnMakerExiting(object sender, EventArgs args)
        {
            visible = choosing = false;
            if (client != null) client.LeaveMaker();
            SaveCapture.Clear();
        }

        private void OnDestroy()
        {
            MakerAPI.MakerExiting -= OnMakerExiting;
            ready = false;
            SaveCapture.Clear();
            if (harmony != null) harmony.UnpatchSelf();
            if (client != null) { client.Stop(); client = null; }
            if (font != null) Destroy(font);
            if (instance == this) instance = null;
        }

        private void Update()
        {
            if (client == null) return;
            if (!picking && picked != null) { string file = picked; picked = null; SetBinding(file); }
            if (!picking && pickerError != null) { AddMessage(UiLanguage.Text("打开窗口失败，请点「输入路径」。", "Picker failed. Use Path. ", "開けません。「パス入力」を使用してください。", "창을 열 수 없습니다. 경로 입력을 사용하세요. ") + pickerError); pickerError = null; }
            if (client.SelectedProgram != program.Value) RefreshEngine();
            if (MakerAPI.InsideAndLoaded)
            {
                if (client.Prompt != null)
                {
                    if (Input.GetKeyDown(KeyCode.Escape)) client.Answer(false);
                }
                else if (shortcut.Value.IsDown() || (DefaultShortcut && Input.GetKey(KeyCode.RightControl) && Input.GetKeyDown(KeyCode.T)))
                { visible = !visible; if (visible) RefreshProfiles(); }
            }
            string message;
            int count = 0;
            while (count++ < 32 && (message = client.Poll()) != null) AddMessage(message);
        }

        internal static void Saved(string path)
        {
            if (!Active) return;
            try
            {
                string full = Path.GetFullPath(path);
                if (!String.Equals(Path.GetExtension(full), ".png", StringComparison.OrdinalIgnoreCase))
                {
                    instance.AddMessage(UiLanguage.Text("只处理 PNG 卡片，已跳过。", "Skipped. PNG only.", "PNG 以外はスキップします。", "PNG만 지원합니다."));
                    return;
                }
                string mode = instance.preset.Value;
                if (mode == "custom")
                {
                    string name = instance.profile.Value;
                    if (String.IsNullOrEmpty(name) || Path.GetFileName(name) != name ||
                        Array.IndexOf(instance.profiles, name) < 0)
                    { instance.AddMessage(UiLanguage.Text("未找到所选桌面预设，本次保留原卡。请刷新预设列表。", "Preset missing. Original kept. Refresh presets.", "設定なし。元カードを保持しました。更新してください。", "프리셋 없음. 원본을 유지했습니다. 새로고침하세요.")); return; }
                    mode = "custom:" + Path.Combine(instance.Folder, name);
                }
                instance.client.Enqueue(full, mode, instance.backup.Value);
                instance.Logger.LogInfo("Maker saved: " + full);
            }
            catch (Exception ex)
            {
                instance.AddMessage(UiLanguage.Text("提交失败 ", "Submission failed · ", "登録失敗 · ", "등록 실패 · ") + ex.Message);
                instance.Logger.LogError(ex);
            }
        }

        internal static void TraceSave(string message)
        {
            if (instance != null) instance.Logger.LogInfo("Maker capture: " + message);
        }

        private void AddMessage(string message)
        {
            if (String.IsNullOrEmpty(message)) return;
            messages.Add(message);
            toast = message;
            toastUntil = Time.realtimeSinceStartup + 6f;
            if (messages.Count > 50) messages.RemoveAt(0);
            scroll.y = 100000;
            Logger.LogInfo(message);
        }

        private bool DefaultShortcut
        {
            get { return shortcut.Value.Equals(new KeyboardShortcut(KeyCode.T, KeyCode.LeftControl)); }
        }

        private void DrawConfirm(int id)
        {
            Fill(new Rect(0,0,440,206),new Color(.12f,.17f,.23f));
            Fill(new Rect(0,0,440,38),new Color(.49f,.24f,.12f));
            GUI.Label(new Rect(14,7,414,27), UiLanguage.Text("确认压缩后不保留原卡？", "Compress without a backup?", "元カードを残さずに圧縮しますか？", "원본을 보관하지 않고 압축할까요?"));
            GUI.Label(new Rect(14,46,412,42), promptFile);
            GUI.Label(new Rect(14,91,412,55), UiLanguage.Text("游戏已保存这张卡。压缩成功后将覆盖原文件，不留备份。\n压缩可能损失细节，无法从压缩卡恢复原始画质。", "Compression will overwrite the saved card without a backup.\nLost detail cannot be recovered.", "圧縮に成功すると保存済みカードを上書きします。\nバックアップは残らず、失われた画質は復元できません。", "압축에 성공하면 저장된 카드를 백업 없이 덮어씁니다.\n손실된 화질은 복원할 수 없습니다."), new GUIStyle(GUI.skin.label) { wordWrap = true });
            if (GUI.Button(new Rect(14,154,196,36), UiLanguage.Text("仅保存原卡  ·  Esc", "Keep original · Esc", "元カードのみ保存 · Esc", "원본만 저장 · Esc"))) client.Answer(false);
            if (GUI.Button(new Rect(224,154,202,36), UiLanguage.Text("确认压缩，不留备份", "Overwrite, no backup", "バックアップなしで上書き", "백업 없이 덮어쓰기")) &&
                Time.realtimeSinceStartup - promptStart > .3f) client.Answer(true);
        }

        private void OnGUI()
        {
            if (!MakerAPI.InsideAndLoaded) return;
            Font oldFont = GUI.skin.font;
            if (font == null)
            {
                try { font = Font.CreateDynamicFontFromOSFont(new string[] { "Microsoft YaHei", "SimHei", "Arial" }, 16); }
                catch (Exception) { }
            }
            if (font != null) GUI.skin.font = font;
            try
            {
            string pending = client == null ? null : client.Prompt;
            if (pending != null)
            {
                if (promptFile != pending) { promptFile = pending; promptStart = Time.realtimeSinceStartup; }
                Rect box = new Rect(Screen.width/2-220, Screen.height/2-103,440,206);
                GUI.ModalWindow(Id.GetHashCode()+1, box, DrawConfirm, "");
                KKAPI.Utilities.IMGUIUtils.EatInputInRect(box);
                return;
            }
            promptFile = null;
            if (!hideButton.Value)
            {
                int selected = Array.IndexOf(Values, preset == null ? "closed" : preset.Value);
                if (selected < 0) selected = 0;
                var toggle = new Rect(Screen.width / 2 - 118, 8, 236, 31);
                Fill(toggle, new Color(.12f,.23f,.32f));
                string label = preset.Value == "custom" ? UiLanguage.Text("自定义", "Custom", "カスタム", "사용자 설정") : ModeLabel(selected);
                if (GUI.Button(toggle, UiLanguage.Text("卡片压缩 · ", "Compress · ", "カード圧縮 · ", "카드 압축 · ") + label + "   " + (DefaultShortcut ? "Ctrl+T" : shortcut.Value.ToString())))
                { visible = !visible; if (visible) RefreshProfiles(); }
                KKAPI.Utilities.IMGUIUtils.EatInputInRect(toggle);
            }
            if (visible)
            {
                if (window.x < 0) window.x = Screen.width / 2 - 215;
                window.x = Mathf.Clamp(window.x, 0, Mathf.Max(0, Screen.width - window.width));
                window.y = Mathf.Clamp(window.y, 0, Mathf.Max(0, Screen.height - 30));
                window = GUI.Window(Id.GetHashCode(), window, DrawWindow, "");
                KKAPI.Utilities.IMGUIUtils.EatInputInRect(window);
            }
            else if (toast != null && Time.realtimeSinceStartup < toastUntil)
            {
                GUIStyle notice = new GUIStyle(GUI.skin.box);
                notice.wordWrap = true;
                notice.alignment = TextAnchor.MiddleLeft;
                Rect area = new Rect(Screen.width / 2 - 215, 45, 430, Mathf.Max(36, notice.CalcHeight(new GUIContent(toast), 420) + 10));
                Fill(area, new Color(.1f,.18f,.25f));
                GUI.Box(area, toast, notice);
            }
            }
            finally { GUI.skin.font = oldFont; }
        }

        private static void Fill(Rect area, Color color)
        {
            Color original = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = original;
        }

        private void DrawWindow(int id)
        {
            Fill(new Rect(0,0,430,412),new Color(.12f,.17f,.23f));
            Fill(new Rect(0,0,430,34),new Color(.14f,.26f,.35f));
            GUI.Label(new Rect(12, 5, 292, 24), UiLanguage.Text("卡片压缩 · 保存人物卡和服装卡时处理", "Card compression on save", "保存時にカードを圧縮", "저장 시 카드 압축"));
            if (GUI.Button(new Rect(306, 3, 112, 28), UiLanguage.Caption))
            {
                UiLanguage.Next();
                if (program != null) Binding.Resolve(program.Value, out engineStatus);
                AddMessage(UiLanguage.Caption);
            }
            for (int i = 0; i < Values.Length; i++)
            {
                Color old = GUI.color;
                Rect button = new Rect(12 + i * 102, 46, 98, 34);
                if (preset != null && preset.Value == Values[i])
                    Fill(button,new Color(.12f,.68f,.60f));
                if (GUI.Button(button, ModeLabel(i)) && ready)
                {
                    choosing = false;
                    preset.Value = Values[i];
                    AddMessage(UiLanguage.Text("模式已切换为", "Mode · ", "モード · ", "모드 · ") + ModeLabel(i));
                }
                GUI.color = old;
            }
            Rect select = new Rect(12,88,258,32);
            if (preset.Value == "custom") Fill(select, new Color(.12f,.68f,.60f));
            if (GUI.Button(select, preset.Value == "custom" ? UiLanguage.Text("预设  ", "Preset  ", "設定  ", "프리셋  ") + profile.Value : UiLanguage.Text("选择桌面自定义预设  ▾", "Desktop preset  ▾", "デスクトップのプリセット  ▾", "데스크톱 프리셋  ▾")))
            { editingPath = false; choosing = !choosing; if (choosing) RefreshProfiles(); }
            if (GUI.Button(new Rect(274,88,68,32),UiLanguage.Text("刷新", "Refresh", "更新", "새로고침"))) { RefreshProfiles(); editingPath = false; choosing = true; }
            if (GUI.Button(new Rect(346,88,72,32),UiLanguage.Text("目录", "Folder", "フォルダ", "폴더"))) OpenFolder();
            var hint = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = false };
            hint.normal.textColor = new Color(.74f,.84f,.91f);
            GUI.Label(new Rect(12,122,406,21), UiLanguage.Text("桌面版「工具箱 → 压缩预设」另存 JSON 到此目录，再点刷新。", "Save preset JSON here from the desktop toolbox, then refresh.", "デスクトップのツールで設定をここに JSON 保存して更新。", "데스크톱 도구에서 여기에 JSON을 저장한 뒤 새로고침하세요."), hint);
            backup.Value = GUI.Toggle(new Rect(14,147,400,26),backup.Value, backup.Value ?
                UiLanguage.Text(" 保留原卡   ·   CardTexTool/Backups", " Keep original   ·   CardTexTool/Backups", " 元カードを保存   ·   CardTexTool/Backups", " 원본 보관   ·   CardTexTool/Backups") : UiLanguage.Text(" 保留原卡   ·   已关闭，每次保存需确认", " Keep original   ·   Off, ask on each save", " 元カードを保存   ·   オフ、毎回確認", " 원본 보관   ·   꺼짐, 저장할 때마다 확인"));
            GUI.Label(new Rect(12,170,406,22),new GUIContent(engineStatus, program == null ? "" : program.Value),hint);
            Fill(new Rect(12,195,406,166),new Color(.075f,.115f,.16f));
            if (editingPath)
            {
                GUI.Label(new Rect(20,201,390,44),UiLanguage.Text("粘贴桌面版安装目录或 KoiCardTexTool.Desktop.exe 的完整路径，然后点击确认绑定。", "Paste the desktop folder or the full path to\nKoiCardTexTool.Desktop.exe, then click Link.", "フォルダまたは KoiCardTexTool.Desktop.exe の\nフルパスを貼り付けて「連携」を押してください。", "설치 폴더 또는 KoiCardTexTool.Desktop.exe의\n전체 경로를 붙여넣고 연결을 누르세요."));
                pathInput = GUI.TextField(new Rect(20,250,388,31),pathInput,2048);
                if (GUI.Button(new Rect(20,289,110,30),UiLanguage.Text("确认绑定", "Link", "連携", "연결"))) ApplyPath();
                if (GUI.Button(new Rect(138,289,88,30),UiLanguage.Text("取消", "Cancel", "キャンセル", "취소"))) editingPath = false;
                if (messages.Count > 0) GUI.Label(new Rect(20,327,390,26),messages[messages.Count-1]);
            }
            else if (choosing)
            {
                GUI.Label(new Rect(18,199,396,26),UiLanguage.Text("选择预设文件（JSON 或内嵌预设的 PNG）", "Select a preset (JSON or PNG with preset)", "プリセットを選択（JSON または設定入り PNG）", "프리셋 선택 (JSON 또는 설정이 포함된 PNG)"));
                profileScroll = GUI.BeginScrollView(new Rect(15,227,400,128),profileScroll,
                    new Rect(0,0,375,Mathf.Max(122,profiles.Length*34)));
                if (profiles.Length == 0) GUI.Label(new Rect(9,8,354,30),UiLanguage.Text("目录中没有预设", "No presets found", "プリセットがありません", "프리셋 없음"));
                for (int i=0;i<profiles.Length;i++)
                    if (GUI.Button(new Rect(4,i*34,370,31),profiles[i]) && ready)
                    {
                        profile.Value = profiles[i];
                        preset.Value = "custom";
                        choosing = false;
                        AddMessage(UiLanguage.Text("已选择桌面预设 ", "Preset · ", "プリセット · ", "프리셋 · ") + profile.Value);
                    }
                GUI.EndScrollView();
            }
            else
            {
            GUIStyle row = new GUIStyle(GUI.skin.label);
            row.wordWrap = true;
            float height = 0;
            foreach (string m in messages) height += row.CalcHeight(new GUIContent(m), 373) + 7;
            height = Mathf.Max(160, height);
            scroll = GUI.BeginScrollView(new Rect(12, 197, 406, 162), scroll, new Rect(0, 0, 378, height));
            float y = 0;
            foreach (string m in messages)
            {
                float h = row.CalcHeight(new GUIContent(m), 373) + 7;
                GUI.Label(new Rect(3, y, 373, h), m, row);
                y += h;
            }
            GUI.EndScrollView();
            }
            bool enabled = GUI.enabled;
            GUI.enabled = ready && !picking;
            if (GUI.Button(new Rect(12, 372, 100, 30), picking ? UiLanguage.Text("选择中…", "Picking…", "選択中…", "선택 중…") : UiLanguage.Text("绑定主程序", "Link app", "アプリ連携", "앱 연결"))) Browse();
            if (GUI.Button(new Rect(116, 372, 78, 30), UiLanguage.Text("输入路径", "Path", "パス入力", "경로 입력")))
            {
                choosing = false;
                editingPath = !editingPath;
                if (editingPath) pathInput = program.Value;
            }
            if (GUI.Button(new Rect(198, 372, 76, 30), UiLanguage.Text("检测连接", "Test", "接続確認", "연결 확인"))) { RefreshEngine(); editingPath = choosing = false; client.CheckEngine(); }
            if (GUI.Button(new Rect(278, 372, 80, 30), UiLanguage.Text("解除绑定", "Unlink", "解除", "연결 해제"))) { editingPath = false; SetBinding(""); }
            GUI.enabled = enabled;
            if (GUI.Button(new Rect(362, 372, 56, 30), UiLanguage.Text("收起", "Hide", "閉じる", "닫기"))) visible = false;
            GUI.DragWindow(new Rect(0, 0, 302, 24));
        }
    }

    // Capture only writes reached through Maker's own save button or confirmation dialog.
    // Coordinate saving resumes in a coroutine after the confirmation callback returns.
    internal static class SaveCapture
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic;
        [ThreadStatic] internal static int CharacterDepth;
        [ThreadStatic] internal static int DialogDepth;
        [ThreadStatic] internal static int CoordinateDepth;
        private static readonly HashSet<object> Iterators = new HashSet<object>();

        private static MethodInfo Require(Type type, string name)
        {
            MethodInfo result = type.GetMethod(name, Flags);
            if (result == null) throw new MissingMethodException(type.FullName, name);
            return result;
        }

        private static Type RequireNested(Type type, string fragment)
        {
            foreach (Type nested in type.GetNestedTypes(Flags))
                if (nested.Name.IndexOf(fragment, StringComparison.Ordinal) >= 0) return nested;
            throw new TypeLoadException(type.FullName + "+" + fragment);
        }

        private static HarmonyMethod PatchMethod(Type type, string name)
        {
            return new HarmonyMethod(Require(type, name));
        }

        private static HarmonyMethod BeforeCardSavePatch()
        {
            HarmonyMethod prefix = PatchMethod(typeof(CharacterScope), "Prefix");
            prefix.priority = Priority.First;
            prefix.before = new string[] { "MakerCardSave" };
            return prefix;
        }

        private static HarmonyMethod EarlyWriterPrefix()
        {
            HarmonyMethod prefix = PatchMethod(typeof(CharacterWriter), "Prefix");
            prefix.priority = Priority.First;
            return prefix;
        }

        internal static void Install(Harmony harmony)
        {
            Type dialog = RequireNested(typeof(CustomCheckWindow), "<Start>c__AnonStorey0");
            Type iterator = RequireNested(typeof(CustomCoordinateFile), "<CreateCoordinateFileCoroutine>");
            MethodInfo charButton = Require(typeof(CustomControl), "<Start>m__8");
            MethodInfo dialogButton = Require(dialog, "<>m__0");
            MethodInfo overwrite = Require(typeof(CustomCharaFile), "OverwriteCharaFile");
            MethodInfo factory = Require(typeof(CustomCoordinateFile), "CreateCoordinateFileCoroutine");
            MethodInfo moveNext = Require(iterator, "MoveNext");
            MethodInfo charSave = typeof(ChaFileControl).GetMethod("SaveCharaFile", Flags, null,
                new Type[] { typeof(string), typeof(byte), typeof(bool) }, null);
            MethodInfo coordSave = typeof(ChaFileCoordinate).GetMethod("SaveFile", Flags, null,
                new Type[] { typeof(string) }, null);
            if (charSave == null || coordSave == null) throw new MissingMethodException("Maker save methods");
            // These callbacks and the coroutine are version-specific. Refuse changed methods.
            if (!Calls(charButton, charSave) || !Calls(overwrite, charSave) || !Calls(moveNext, coordSave))
                throw new InvalidOperationException("Maker save flow has changed");
            // KKAPI can replace the button callback and save inside its prefix.
            // Enter the scope before its prefix, including when it skips the original.
            harmony.Patch(charButton, BeforeCardSavePatch(), null, null,
                PatchMethod(typeof(CharacterScope), "Finalizer"), null);
            harmony.Patch(dialogButton, PatchMethod(typeof(DialogScope), "Prefix"), null, null,
                PatchMethod(typeof(DialogScope), "Finalizer"), null);
            harmony.Patch(overwrite, PatchMethod(typeof(OverwriteScope), "Prefix"), null, null,
                PatchMethod(typeof(OverwriteScope), "Finalizer"), null);
            harmony.Patch(factory, null, PatchMethod(typeof(IteratorFactory), "Postfix"));
            harmony.Patch(moveNext, PatchMethod(typeof(IteratorScope), "Prefix"),
                PatchMethod(typeof(IteratorScope), "Postfix"), null, PatchMethod(typeof(IteratorScope), "Finalizer"), null);
            harmony.Patch(charSave, EarlyWriterPrefix(),
                PatchMethod(typeof(CharacterWriter), "Postfix"));
            harmony.Patch(coordSave, null, PatchMethod(typeof(CoordinateWriter), "Postfix"));
        }

        private static bool Calls(MethodInfo caller, MethodInfo target)
        {
            byte[] il = caller.GetMethodBody().GetILAsByteArray();
            for (int i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != 0x28 && il[i] != 0x6f) continue;
                int token = BitConverter.ToInt32(il, i + 1);
                try
                {
                    MethodBase method = caller.Module.ResolveMethod(token);
                    if (method != null && method.Module == target.Module && method.MetadataToken == target.MetadataToken)
                        return true;
                }
                catch (ArgumentException) { }
                catch (BadImageFormatException) { }
            }
            return false;
        }

        internal static void Clear() { Iterators.Clear(); CharacterDepth = DialogDepth = CoordinateDepth = 0; }

        private static class CharacterScope
        {
            private static void Prefix(out bool __state)
            {
                __state = Plugin.Active;
                if (__state)
                {
                    CharacterDepth++;
                    Plugin.TraceSave("角色保存按钮进入");
                }
            }
            private static Exception Finalizer(Exception __exception, bool __state)
            {
                if (__state) CharacterDepth--;
                return __exception;
            }
        }
        private static class DialogScope
        {
            private static void Prefix(out bool __state)
            {
                __state = Plugin.Active;
                if (__state) DialogDepth++;
            }
            private static Exception Finalizer(Exception __exception, bool __state)
            {
                if (__state) DialogDepth--;
                return __exception;
            }
        }
        private static class OverwriteScope
        {
            private static void Prefix(out bool __state)
            {
                __state = Plugin.Active && DialogDepth > 0;
                if (__state) CharacterDepth++;
            }
            private static Exception Finalizer(Exception __exception, bool __state)
            {
                if (__state) CharacterDepth--;
                return __exception;
            }
        }
        private static class IteratorFactory
        {
            private static void Postfix(IEnumerator __result)
            {
                if (Plugin.Active && DialogDepth > 0 && __result != null) Iterators.Add(__result);
            }
        }
        private static class IteratorScope
        {
            private static void Prefix(object __instance, out bool __state)
            {
                __state = Iterators.Contains(__instance);
                if (__state) CoordinateDepth++;
            }
            private static void Postfix(object __instance, bool __result)
            {
                if (!__result) Iterators.Remove(__instance);
            }
            private static Exception Finalizer(object __instance, Exception __exception, bool __state)
            {
                if (__state) CoordinateDepth--;
                if (__exception != null) Iterators.Remove(__instance);
                return __exception;
            }
        }
        private static class CharacterWriter
        {
            private static void Prefix(ChaFileControl __instance, string filename, byte sex, bool newFile, out string __state)
            {
                __state = null;
                if (!Plugin.Active) return;
                Plugin.TraceSave("角色写入入口，按钮作用域 " + CharacterDepth);
                if (CharacterDepth <= 0 || String.IsNullOrEmpty(filename)) return;
                try
                {
                    __state = __instance.ConvertCharaFilePath(filename, sex, newFile);
                    Plugin.TraceSave("角色目标 " + __state);
                }
                catch (Exception ex) { Plugin.TraceSave("角色路径解析失败 " + ex.Message); }
            }
            private static void Postfix(bool __result, string __state)
            {
                if (__state == null) return;
                Plugin.TraceSave("角色写入返回 " + __result);
                if (__result) Plugin.Saved(__state);
            }
        }
        private static class CoordinateWriter
        {
            private static void Postfix(string path)
            {
                if (Plugin.Active && CoordinateDepth > 0 && !String.IsNullOrEmpty(path)) Plugin.Saved(path);
            }
        }
    }
}
