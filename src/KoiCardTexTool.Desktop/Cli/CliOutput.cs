using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KoiCardTexTool
{
    internal sealed class CliOutput(TextWriter output) : IDisposable
    {
        StreamWriter log;

        [StructLayout(LayoutKind.Sequential)]
        struct FileStandardInfo
        {
            public long AllocationSize, EndOfFile;
            public uint NumberOfLinks;
            public byte DeletePending, Directory;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass,
            out FileStandardInfo info, uint size);

        internal void OpenLog(string path)
        {
            // Inspect the handle we will write before truncating any existing file.
            const int FileStandardInfoClass = 1;
            if (new FileInfo(path).LinkTarget != null)
                throw new IOException("日志不能写入链接文件，请另选路径。");
            var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
            try
            {
                if (!GetFileInformationByHandleEx(stream.SafeFileHandle, FileStandardInfoClass,
                    out var info, (uint)Marshal.SizeOf<FileStandardInfo>()) || info.NumberOfLinks != 1)
                    throw new IOException("日志文件存在多个链接或无法确认文件状态，请另选路径。");
                stream.SetLength(0);
                log = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            }
            catch { stream.Dispose(); throw; }
        }

        internal void W(string message)
        {
            try { output.WriteLine(message); } catch { }
            try { log?.WriteLine(message); } catch { }
        }

        public void Dispose() => log?.Dispose();

        internal int Usage()
        {
            W(@"KoiCardTexTool - Koikatsu 衣服卡贴图压缩工具（原生 EXE，不需要 Python）

GUI:   KoiCardTexTool.Desktop.exe                  （双击运行）

CLI:
  KoiCardTexTool.Desktop.exe scan     <card.png|目录> [...] [recurse=0] [log=out.txt]
  KoiCardTexTool.Desktop.exe parts    <card.png> [log=out.txt]
  KoiCardTexTool.Desktop.exe preset   <card.png> <out.json> [parts=部位:格式:最大边,...] [tex=TexID:格式:最大边,...]
                              [source=名字] [log=out.txt]
  KoiCardTexTool.Desktop.exe compress <in> <out> [max_size] [mode] [quality] [mask_size] [only=A,B] [texjobs=N] [adaptive=0|compact|balanced|quality]
                              [slots=部位:格式:最大边,...] [preset=preset.json] [log=out.txt]
  KoiCardTexTool.Desktop.exe batch    <in_dir> [out_dir] [max_size] [mode] [quality] [mask_size]
                              [plan=plan.json] [preset=preset.json] [recurse=0|1] [suffix=[zip]] [jobs=N] [memorymb=128..8192] [texjobs=N] [adaptive=0|compact|balanced|quality] [log=out.txt]
  compress 和 batch 可选 copyskips=1，原样复制无法解析或不匹配的输入，不会自动修复。
  memorymb 只用于批量调度，按 MiB 估算并发占用。至少处理一张卡，实际进程内存可能更高。
  KoiCardTexTool.Desktop.exe extract  <card.png|目录> [out_dir] [recurse=0|1] [format=orig|png]
                              [purpose=all|clothes|accessory|body|referenced|orphan]
                              [overwrite=0|1] [flat=1] [manifest=0] [log=out.txt]
  KoiCardTexTool.Desktop.exe check    <in.png> [log=out.txt]
  KoiCardTexTool.Desktop.exe repair-length <in.png> <new.png> [log=out.txt]
  KoiCardTexTool.Desktop.exe delete   <in.png> <out.png> texids=6,7 | texids=orphans
                              [overwrite=1] [log=out.txt]

mode   = png | jpg | auto（默认）| maintex（只压 MainTex，其余贴图字节不动）
max_size / mask_size = 最长边上限，0 = 不缩放

preset = 预设：一张卡调好后导出的「部位规则 + 单张贴图规则 + 通用设置」，可套用到同款服装的其它卡
         （只有贴图不同的那种）。跨卡靠「部位|材质|属性」绑定签名匹配（材质名自动忽略
         .MECopyN 副本后缀），TexID 平移也能对上；对不上的会在日志里列出来。
         压之前先算「同款匹配度」：低于 minMatch（默认 0.5）就跳过不压，日志写明匹配度；
         加 force=1 则改用通用设置整卡压（不同款也能压，但只用通用设置，不套部位/单张规则）。
         导出: preset 卡A.png a.json parts=top:auto:512 tex=26:png:256 uniform=auto:1024 minmatch=0.5
         套用: batch D:\同款卡 preset=a.json        （不同款的卡会被跳过）
               batch D:\混装 preset=a.json force=1  （不同款的也按通用设置压）
         预设里的单张贴图规则优先级最高（压过部位规则与共用规则）。

parts  = 列出一张卡里每个部位有哪些贴图

slots= = 单服装卡细分压缩（只对单张卡生效）。部位写法：数字或名字关键词
         服装：0 top / 1 bot / 2 bra / 3 shorts / 4 gloves / 5 panst / 6 socks
               7 shoes_inner / 8 shoes_outer
         饰品：1000+n（acc3 等同于 1003）
         格式：keep | png | jpeg | auto（默认 auto）；最大边省略 = 1024
         例：slots=0:auto:1024,7:png:512     slots=top,bot,8:jpeg:2048
         没写进 slots= 的部位一律原样不动；被多个部位共用的贴图，
         必须那些部位**全部**写进 slots= 才会动，合并时格式取最保守、尺寸取最大。

batch 给目录时默认递归读所有子文件夹，输出按同样结构摆回去：
  · 省略 out_dir → 输出到 <in_dir>\<in_dir 的名字>[zip]\
  · 输出卡片名默认是「原名[zip].png」，用 suffix= 改（suffix= 空表示保持原名）
  · 以 [zip] 结尾的目录 / 带 .koicardtex-outdir 标记的目录不会被当作输入
  · recurse=0 只读顶层

extract = 把卡片里的贴图导出到磁盘（只读，不改卡片）：
  · 默认保持原格式（PNG/JPEG/HDR/EXR 原字节），按卡分目录，并写 manifest.csv
  · format=png 统一转 PNG（HDR 做色调映射；EXR 不支持）；flat=1 全部平铺到输出目录
  · purpose= 只导某一类：衣服 / 饰品 / 身体 / 有引用 / 未引用
  · 输出目录默认：目录 → <目录>\_textures，单卡 → <父目录>\_textures
  · manifest.csv 记录每张贴图的 TexID、类型、用途、尺寸、字节、槽位、材质、属性、文件
  · 例：extract D:\cards D:\tex purpose=clothes recurse=1
        extract card.png format=png overwrite=1

delete = 从卡片里物理删除指定贴图（同时清理材质绑定），另存为新卡：
  · texids= 逗号分隔的 TexID；texids=orphans 删除所有没有任何部位引用的贴图
  · 默认拒绝覆盖输入卡；确实要覆盖就加 overwrite=1（先备份）
  · 删除后自动复检：被删 TexID 不残留、无悬空引用、PNG 结构完整
  · 例：delete card.png out.png texids=6,7
        delete card.png out.png texids=orphans");
            return 1;
        }
    }
}
