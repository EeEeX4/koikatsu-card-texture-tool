using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace KoiCardTexTool
{
    public static partial class TexTool
    {
        // ---------------------------------------------------------------- 按部位扫描
        // 给「按部位压缩」分页用：一张卡里每个部位有哪些贴图、每张贴图多大、
        // 以及每张贴图还被哪些别的部位共用（共用的只能有一种处理方式）。

        /// <summary>一张贴图被哪些类别的槽位使用。可以同时成立：
        /// 人物卡里同一张图常被多套换装共用，甚至既挂在服装槽又挂在饰品槽。</summary>
        [Flags]
        public enum TexUse { None = 0, Clothes = 1, Accessory = 2, Body = 4 }

        /// <summary>槽位键 → 用途标记。人物卡的键要先剥掉组号（Chara.KeySlot），
        /// 否则 100000+ 的键会被误判成"身体"。</summary>
        public static TexUse UseOf(List<int> slotKeys)
        {
            TexUse u = TexUse.None;
            if (slotKeys == null) return u;
            foreach (var k in slotKeys)
            {
                int raw = Chara.IsCharaKey(k) ? Chara.KeySlot(k) : k;
                int ot = Card.SlotObjType(raw);
                if (ot == Card.ObjClothes) u |= TexUse.Clothes;
                else if (ot == Card.ObjAccessory) u |= TexUse.Accessory;
                else u |= TexUse.Body;
            }
            return u;
        }

        /// <summary>机器可读的用途 token（manifest.csv / CLI 过滤用）：
        /// clothes / accessory / body / 组合（clothes+accessory）/ orphan。</summary>
        public static string UseToken(List<int> slotKeys)
        {
            var u = UseOf(slotKeys);
            if (u == TexUse.None) return "orphan";
            var l = new List<string>();
            if ((u & TexUse.Clothes) != 0) l.Add("clothes");
            if ((u & TexUse.Accessory) != 0) l.Add("accessory");
            if ((u & TexUse.Body) != 0) l.Add("body");
            return string.Join("+", l.ToArray());
        }

        /// <summary>给人看的用途短文本（界面「用途」列）：
        /// 衣服·top+bra / 饰品·acc3 / 身体 / 未引用。衣服槽用机器名（top/bot/…），
        /// 这样跨语言界面也不需要翻译；槽位编号排序后再拼，顺序稳定。</summary>
        public static string UseLabel(List<int> slotKeys)
        {
            return UseLabelCore(slotKeys, delegate (string s) { return s; });
        }

        static string UseLabelCore(List<int> slotKeys, Func<string, string> tr)
        {
            if (slotKeys == null || slotKeys.Count == 0) return tr("未引用");
            var clothes = new List<int>();
            var acc = new List<int>();
            bool body = false;
            foreach (var k in slotKeys)
            {
                int raw = Chara.IsCharaKey(k) ? Chara.KeySlot(k) : k;
                int ot = Card.SlotObjType(raw), sn = Card.SlotIndex(raw);
                if (ot == Card.ObjClothes) { if (!clothes.Contains(sn)) clothes.Add(sn); }
                else if (ot == Card.ObjAccessory) { if (!acc.Contains(sn)) acc.Add(sn); }
                else body = true;
            }
            clothes.Sort();
            acc.Sort();
            var parts = new List<string>();
            if (clothes.Count > 0)
            {
                var names = new List<string>();
                foreach (var sn in clothes)
                    names.Add(sn >= 0 && sn < Card.ClothesSlotTokens.Length ? Card.ClothesSlotTokens[sn] : ("slot" + sn));
                parts.Add(tr("衣服") + "·" + string.Join("+", names.ToArray()));
            }
            if (acc.Count > 0)
            {
                var names = new List<string>();
                foreach (var sn in acc) names.Add("acc" + sn);
                parts.Add(tr("饰品") + "·" + string.Join("+", names.ToArray()));
            }
            if (body) parts.Add(tr("身体"));
            return string.Join(" / ", parts.ToArray());
        }

        public sealed class PartTex
        {
            public object Id;
            public string Cls = "", Props = "-", Fmt = "";
            public int Dim;                 // 最长边
            public long Bytes;
            public List<int> SlotKeys = new List<int>();
            public string SlotNames = "";
            public List<string> Sigs = new List<string>();     // 绑定签名（预设匹配/导出用）
            /// <summary>这张图被哪类槽位引用（衣服 / 饰品 / 身体，可多选；未引用 = None）。</summary>
            public TexUse Use;
            /// <summary>用途的显示文本（见 <see cref="UseLabel"/>），扫描时算好，界面直接绑。</summary>
            public string UseText = "";
            public bool Shared { get { return SlotKeys.Count > 1; } }
        }

        public sealed class PartInfo
        {
            public int SlotKey;
            public string Name = "";
            public List<PartTex> Tex = new List<PartTex>();
            public long Bytes;              // 该部位涉及的全部贴图字节（含共享）
            public long OwnBytes;           // 只属于这个部位的
            public int OwnCount;
            public List<string> Materials = new List<string>();
            public string MatText { get { return Materials.Count == 0 ? "-" : string.Join(",", Materials.ToArray()); } }
        }

        public sealed class PartsScan
        {
            public List<PartInfo> Parts = new List<PartInfo>();
            public List<PartTex> All = new List<PartTex>();
            public List<PartTex> Orphans = new List<PartTex>();     // 没有任何部位引用
            public int NTex;
            public long Bytes;
            public string Err = "";
            /// <summary>这次扫描读进来的原始字节（= 整张卡）。调用方要用（读卡名/卡种/预览）
            /// 就直接用它，**别再 ReadAll 一遍** —— 人物卡 270MB，多读一次就是几百毫秒到几秒。</summary>
            public byte[] Raw;
            public PartInfo Find(int slotKey)
            {
                foreach (var p in Parts) if (p.SlotKey == slotKey) return p;
                return null;
            }
        }

        public static PartsScan ScanParts(string path)
        {
            PartsScan res;
            try { res = ScanPartsCore(path); }
            catch (Exception ex) { return new PartsScan { Err = ex.Message }; }
            ScanCachePut(path, res);
            return res;
        }

        // ---- 扫描结果缓存（v2.25）：同一张卡再读一次就不用重扫 ----------------------
        // 只留最近 2 张：够覆盖"两页之间来回切"，又不会把内存吃满。
        // 为了省内存，**只有最新那条保留 Raw**（Raw = 整张卡字节，270MB 级），
        // 旧条目仍可用（表格、规则都在），只是预览会退回按路径读一次。
        sealed class ScanEntry { public string Key; public PartsScan Scan; }
        static readonly List<ScanEntry> scanCache = new List<ScanEntry>();
        static readonly object scanCacheLock = new object();

        static string ScanKey(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                return path + "|" + fi.LastWriteTimeUtc.Ticks + "|" + fi.Length;
            }
            catch { return path; }
        }

        /// <summary>命中缓存就返回上次的扫描结果（按 路径+修改时间+大小 判有效）。</summary>
        public static PartsScan ScanPartsCached(string path)
        {
            string key = ScanKey(path);
            lock (scanCacheLock)
            {
                for (int i = 0; i < scanCache.Count; i++)
                    if (scanCache[i].Key == key && scanCache[i].Scan != null && scanCache[i].Scan.Err.Length == 0)
                    {
                        var e = scanCache[i];
                        scanCache.RemoveAt(i);
                        scanCache.Insert(0, e);
                        CacheHits++;
                        return e.Scan;
                    }
            }
            CacheMiss++;
            var s = ScanParts(path);                    // 内部会放进缓存
            return s;
        }

        static void ScanCachePut(string path, PartsScan s)
        {
            if (s == null || s.Err.Length > 0) return;
            string key = ScanKey(path);
            lock (scanCacheLock)
            {
                for (int i = 0; i < scanCache.Count; i++) if (scanCache[i].Key == key) scanCache.RemoveAt(i);
                scanCache.Insert(0, new ScanEntry { Key = key, Scan = s });
                while (scanCache.Count > 2) scanCache.RemoveAt(scanCache.Count - 1);
                for (int i = 1; i < scanCache.Count; i++) if (scanCache[i].Scan != null) scanCache[i].Scan.Raw = null;
            }
        }

        /// <summary>诊断：扫描缓存命中 / 未命中次数。</summary>
        public static int CacheHits, CacheMiss;

        static PartsScan ScanPartsCore(string path)
        {
            var res = new PartsScan();
            byte[] b;
            var swAll = Stopwatch.StartNew();          // 诊断：KOITEX_SCANTIME=1 时打印分阶段耗时
            int c0 = Card.KeyScanCount; long m0 = Card.KeyScanMs;
            try { b = CardReader.ReadAll(path); }
            catch (Exception ex) { res.Err = ex.Message; return res; }
            long tRead = swAll.ElapsedMilliseconds;
            res.Raw = b;                       // 调用方要卡名/卡种时直接用它，别再读一遍
            res.Bytes = b.Length;
            int end = Card.PngEnd(b);
            if (end < 0) { res.Err = "不是服装卡（没有 PNG/IEND 结构）"; return res; }

            var texmap = CardDocument.Open(b).DictionaryMap;
            if (texmap == null) { res.Err = "卡里没有贴图（没有 MaterialEditor TextureDictionary）"; return res; }
            long tDict = swAll.ElapsedMilliseconds;

            bool chara = Chara.IsCharaCard(b);
            long tChara = swAll.ElapsedMilliseconds;
            var props = Card.TextureProperties(b);
            long tProps = swAll.ElapsedMilliseconds;
            var binds = chara ? null : Card.SlotBindings(b);
            long tBinds = swAll.ElapsedMilliseconds;
            var sigs = SigMap(b, chara);
            long tSigs = swAll.ElapsedMilliseconds;
            // 贴图 → 键；键 → 贴图 / 键 → 材质
            var texKeys = TexKeys(b, chara);
            long tKeys = swAll.ElapsedMilliseconds;
            var chBinds = chara ? Chara.Bindings(b) : null;
            long tChBinds = swAll.ElapsedMilliseconds;

            var texSlots = new Dictionary<object, List<int>>();
            var slotTex = new Dictionary<int, List<object>>();
            var slotMat = new Dictionary<int, List<string>>();
            if (chara)
            {
                foreach (var bd in chBinds)
                {
                    List<object> tl;
                    if (!slotTex.TryGetValue(bd.Key, out tl)) { tl = new List<object>(); slotTex[bd.Key] = tl; }
                    if (!tl.Contains(bd.TexId)) tl.Add(bd.TexId);
                    List<string> ml;
                    if (!slotMat.TryGetValue(bd.Key, out ml)) { ml = new List<string>(); slotMat[bd.Key] = ml; }
                    if (bd.Material.Length > 0 && !ml.Contains(bd.Material)) ml.Add(bd.Material);
                }
                texSlots = texKeys;
            }
            else
            {
                foreach (var bd in binds)
                {
                    List<int> sl;
                    if (!texSlots.TryGetValue(bd.TexId, out sl)) { sl = new List<int>(); texSlots[bd.TexId] = sl; }
                    if (!sl.Contains(bd.SlotKey)) sl.Add(bd.SlotKey);
                    List<object> tl;
                    if (!slotTex.TryGetValue(bd.SlotKey, out tl)) { tl = new List<object>(); slotTex[bd.SlotKey] = tl; }
                    if (!tl.Contains(bd.TexId)) tl.Add(bd.TexId);
                    List<string> ml;
                    if (!slotMat.TryGetValue(bd.SlotKey, out ml)) { ml = new List<string>(); slotMat[bd.SlotKey] = ml; }
                    if (bd.Material.Length > 0 && !ml.Contains(bd.Material)) ml.Add(bd.Material);
                }
            }

            // 每张贴图的公共信息
            var info = new Dictionary<object, PartTex>();
            for (int i = 0; i < texmap.Keys.Count; i++)
            {
                var v = texmap.Vals[i] as BinRef;
                if (v == null) continue;
                var tid = texmap.Keys[i];
                List<string> pl;
                if (!props.TryGetValue(tid, out pl)) pl = new List<string>();
                byte[] raw = v.Bytes();
                var t = new PartTex
                {
                    Id = tid, Cls = Classes.Classify(pl), Props = Card.PropsToString(pl),
                    Fmt = FmtName(Sniff(raw)), Dim = DimOf(raw), Bytes = v.Len
                };
                if (texSlots.ContainsKey(tid)) t.SlotKeys = texSlots[tid];
                t.Use = UseOf(t.SlotKeys);
                t.UseText = UseLabel(t.SlotKeys);
                List<string> sg;
                if (sigs.TryGetValue(tid, out sg)) t.Sigs = sg;
                var names = new List<string>();
                foreach (var sk in t.SlotKeys) names.Add(KName(sk));
                t.SlotNames = names.Count == 0 ? "（无部位引用）" : string.Join(" + ", names.ToArray());
                info[tid] = t;
                res.All.Add(t);
                res.NTex++;
                if (t.SlotKeys.Count == 0) res.Orphans.Add(t);
            }

            // 部位表：卡片里出现过的槽位（按槽位号排序）
            var keys = new List<int>(slotTex.Keys);
            keys.Sort();
            foreach (var sk in keys)
            {
                var pi = new PartInfo { SlotKey = sk, Name = KName(sk) };
                List<string> ml;
                if (slotMat.TryGetValue(sk, out ml)) { ml.Sort(StringComparer.Ordinal); pi.Materials = ml; }
                foreach (var tid in slotTex[sk])
                {
                    PartTex t;
                    if (!info.TryGetValue(tid, out t)) continue;
                    pi.Tex.Add(t);
                    pi.Bytes += t.Bytes;
                    if (!t.Shared) { pi.OwnBytes += t.Bytes; pi.OwnCount++; }
                }
                pi.Tex.Sort(delegate (PartTex x, PartTex y) { return y.Bytes.CompareTo(x.Bytes); });
                res.Parts.Add(pi);
            }
            // 没用到的部位也补一行：衣服卡补 9 个服装槽；人物卡补「角色本体 + 7 套换装」表头
            if (chara)
            {
                for (int g = 0; g <= Chara.CoordNames.Length; g++)
                {
                    int hk = Chara.PackKey(g, 0);
                    if (!slotTex.ContainsKey(hk))
                        res.Parts.Add(new PartInfo { SlotKey = hk, Name = Chara.GroupName(g) });
                }
            }
            else
            {
                for (int sn = 0; sn < Card.ClothesSlotNames.Length; sn++)
                {
                    int sk = Card.SlotKey(Card.ObjClothes, sn);
                    if (!slotTex.ContainsKey(sk))
                        res.Parts.Add(new PartInfo { SlotKey = sk, Name = Card.SlotName(sk) });
                }
            }
            res.Parts.Sort(delegate (PartInfo x, PartInfo y)
            {
                if (x.Tex.Count == 0 && y.Tex.Count > 0) return 1;
                if (y.Tex.Count == 0 && x.Tex.Count > 0) return -1;
                return x.SlotKey.CompareTo(y.SlotKey);
            });
            if (Environment.GetEnvironmentVariable("KOITEX_SCANTIME") == "1")
            {
                Console.WriteLine(string.Format("  [读卡耗时] 文件 {0:F1} MB | 读盘 {1}ms | 解析字典 {2}ms | 判定卡种 {3}ms | " +
                    "属性表 {4}ms | 部位绑定 {5}ms | 签名 {6}ms | 贴图键 {7}ms | 人物卡绑定 {8}ms | " +
                    "收尾 {9}ms || 整文件键扫描 {10} 次 / {11}ms",
                    b.Length / 1048576.0, tRead, tDict - tRead, tChara - tDict,
                    tProps - tChara, tBinds - tProps, tSigs - tBinds, tKeys - tSigs, tChBinds - tKeys,
                    swAll.ElapsedMilliseconds - tChBinds,
                    Card.KeyScanCount - c0, Card.KeyScanMs - m0));
            }
            return res;
        }


        /// <summary>读卡耗时（诊断/自检用）：跑一遍 ScanParts 并回报各阶段毫秒。</summary>
        public static string ScanPartsTimed(string path)
        {
            string old = Environment.GetEnvironmentVariable("KOITEX_SCANTIME");
            int c0 = Card.KeyScanCount; long m0 = Card.KeyScanMs;
            var sw = Stopwatch.StartNew();
            var r = ScanParts(path);
            sw.Stop();
            return string.Format("{0}：共 {1}ms（读盘+解析），整文件键扫描 {2} 次 / {3}ms，{4} 个部位 / {5} 张贴图{6}",
                System.IO.Path.GetFileName(path), sw.ElapsedMilliseconds,
                Card.KeyScanCount - c0, Card.KeyScanMs - m0, r.Parts.Count, r.NTex,
                r.Err.Length > 0 ? "  错误：" + r.Err : "");
        }

        /// <summary>诊断用：读一次卡并回报耗时（不打印到控制台）。</summary>
        public static string ScanPartsDetail(string path)
        {
            int c0 = Card.KeyScanCount; long m0 = Card.KeyScanMs;
            var sw = Stopwatch.StartNew();
            var r = ScanParts(path);
            sw.Stop();
            return string.Format("总 {0}ms（其中整文件键扫描 {1} 次 / {2}ms）",
                sw.ElapsedMilliseconds, Card.KeyScanCount - c0, Card.KeyScanMs - m0);
        }
    }
}
