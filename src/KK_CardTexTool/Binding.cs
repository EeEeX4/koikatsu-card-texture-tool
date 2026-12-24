using System;
using System.IO;
using System.Runtime.InteropServices;

namespace KKCardTexTool
{
    internal static class Binding
    {
        internal const string Desktop = "KoiCardTexTool.Desktop.exe";

        internal static bool Valid(string file)
        {
            if (String.IsNullOrEmpty(file) || !Path.IsPathRooted(file) || !File.Exists(file)) return false;
            if (!String.Equals(Path.GetFileName(file), Desktop, StringComparison.OrdinalIgnoreCase)) return false;
            string dir = Path.GetDirectoryName(file);
            string stem = Path.GetFileNameWithoutExtension(file);
            foreach (string item in new string[] { stem + ".dll", stem + ".runtimeconfig.json", stem + ".deps.json", "KoiCardTexTool.Core.dll", "KoiCardTexTool.pipe-v1" })
                if (!File.Exists(Path.Combine(dir, item))) return false;
            return true;
        }

        internal static string Resolve(string selected, out string description)
        {
            if (String.IsNullOrEmpty(selected))
            {
                description = UiLanguage.Text("请绑定桌面版 2.0.1 或更新版本的主程序", "Link desktop version 2.0.1 or later", "デスクトップ版 2.0.1 以降と連携してください", "데스크톱 2.0.1 이상을 연결하세요");
                return null;
            }
            if (!Valid(selected))
            {
                description = UiLanguage.Text("主程序路径失效、版本过旧或文件不完整，请重新绑定", "Invalid, outdated or incomplete app. Link again.", "パス、バージョン、ファイルを確認し再連携してください", "경로, 버전 및 파일을 확인하고 다시 연결하세요");
                return null;
            }
            description = UiLanguage.Text("已绑定桌面主程序 · 保存时自动后台压缩", "Desktop linked · Background processing available", "連携済み · バックグラウンド処理可能", "연결됨 · 백그라운드 처리 가능");
            return selected;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Dialog
        {
            public int size;
            public IntPtr owner, instance, filter, custom;
            public int maxCustom, index;
            public IntPtr file;
            public int maxFile;
            public IntPtr fileTitle;
            public int maxTitle;
            public IntPtr initial, title;
            public int flags;
            public short offset, extension;
            public IntPtr defExt, data, hook, template, reserved;
            public int reservedWord, flagsEx;
        }
        [DllImport("comdlg32.dll", ExactSpelling = true)]
        private static extern bool GetOpenFileNameW(ref Dialog dialog);
        [DllImport("comdlg32.dll")]
        private static extern int CommDlgExtendedError();
        [DllImport("user32.dll")]
        internal static extern IntPtr GetActiveWindow();

        [DllImport("ole32.dll")]
        private static extern int OleInitialize(IntPtr reserved);
        [DllImport("ole32.dll")]
        private static extern void OleUninitialize();

        internal static string Pick(IntPtr owner, string initial)
        {
            // Unity 5 Mono rejects Thread.SetApartmentState. Initialize OLE on
            // the dialog thread itself and balance both S_OK and S_FALSE.
            int hr = OleInitialize(IntPtr.Zero);
            if (hr < 0) throw new IOException("OLE 0x" + hr.ToString("X8"));
            try { return ShowDialog(owner, initial); }
            finally { OleUninitialize(); }
        }

        private static string ShowDialog(IntPtr owner, string initial)
        {
            Dialog d = new Dialog();
            d.size = Marshal.SizeOf(typeof(Dialog));
            d.owner = owner;
            d.index = 1;
            d.maxFile = 32768;
            d.flags = 0x80000 | 0x1000 | 0x800 | 0x8 | 0x4;
            try
            {
                d.file = Marshal.AllocHGlobal(2 * d.maxFile);
                Marshal.WriteInt16(d.file, 0);
                d.initial = Marshal.StringToHGlobalUni(initial);
                d.filter = Marshal.StringToHGlobalUni(UiLanguage.Text("桌面主程序 (KoiCardTexTool.Desktop.exe)\0KoiCardTexTool.Desktop.exe\0\0", "Desktop (KoiCardTexTool.Desktop.exe)\0KoiCardTexTool.Desktop.exe\0\0", "アプリ (KoiCardTexTool.Desktop.exe)\0KoiCardTexTool.Desktop.exe\0\0", "앱 (KoiCardTexTool.Desktop.exe)\0KoiCardTexTool.Desktop.exe\0\0"));
                d.title = Marshal.StringToHGlobalUni(UiLanguage.Text("绑定 KoiCardTexTool.Desktop.exe", "Link KoiCardTexTool.Desktop.exe", "KoiCardTexTool.Desktop.exe を選択", "KoiCardTexTool.Desktop.exe 연결"));
                if (GetOpenFileNameW(ref d)) return Marshal.PtrToStringUni(d.file);
                int error = CommDlgExtendedError();
                if (error != 0) throw new IOException("文件选择窗口错误 " + error);
                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(d.file);
                Marshal.FreeHGlobal(d.initial);
                Marshal.FreeHGlobal(d.filter);
                Marshal.FreeHGlobal(d.title);
            }
        }
    }
}
