using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace KKCardTexTool
{
    // The game thread only queues work and drains messages. All disk and pipe I/O
    // is performed by one background thread. The worker never receives the card path.
    internal sealed class Client
    {
        private sealed class SkipJob : Exception
        {
            internal SkipJob(string reason) : base(reason) { }
        }
        private sealed class Job
        {
            internal string Path;
            internal string Preset;
            internal bool Backup;
            internal int Session;
            internal long Size;
            internal DateTime Written;
        }

        private int session;
        private string prompt;
        private bool approved;

        internal string Prompt { get { lock (gate) return prompt; } }

        internal void Answer(bool yes)
        {
            lock (gate)
            {
                if (prompt == null) return;
                approved = yes;
                prompt = null;
                Monitor.PulseAll(gate);
            }
        }

        internal void LeaveMaker()
        {
            lock (gate)
            {
                session++;
                Answer(false);
            }
        }

        private void Confirm(Job job)
        {
            if (job.Backup) return;
            lock (gate)
            {
                if (job.Session != session || stopping) throw new SkipJob(UiLanguage.Text("已退出捏人界面，保留原卡", "Left Maker. Original kept.", "終了。元カードを保持。", "종료. 원본 유지"));
                approved = false;
                prompt = Path.GetFileName(job.Path);
                while (prompt != null && !stopping) Monitor.Wait(gate);
                if (!approved || stopping || job.Session != session)
                    throw new SkipJob(UiLanguage.Text("本次仅保存原卡", "Original kept", "元カードのみ保存", "원본만 저장"));
            }
        }

        private readonly object gate = new object();
        private readonly Queue<Job> jobs = new Queue<Job>();
        private readonly Queue<string> messages = new Queue<string>();
        private readonly HashSet<string> pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly string pluginDirectory;
        private readonly Thread thread;
        private volatile bool stopping;
        // The following fields are accessed only by the background thread.
        private Process worker;
        private string pipeName;
        private string runningEngine;
        internal volatile string SelectedProgram;
        internal void CheckEngine()
        {
            lock (gate)
            {
                if (stopping) return;
                jobs.Enqueue(new Job());
                Monitor.PulseAll(gate);
            }
        }

        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly byte[] PngSignature = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };

        internal Client(string pluginDirectory)
        {
            this.pluginDirectory = pluginDirectory;
            thread = new Thread(new ThreadStart(Run));
            thread.IsBackground = true;
            thread.Name = "KK CardTexTool queue";
            thread.Start();
        }

        internal void Enqueue(string absolutePath, string preset, bool backup = true)
        {
            string path;
            try
            {
                if (String.IsNullOrEmpty(absolutePath) || !Path.IsPathRooted(absolutePath))
                    throw new ArgumentException("需要卡片的绝对路径");
                path = Path.GetFullPath(absolutePath);
                if (!String.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("只支持 PNG 卡片");
                if (preset != "compact" && preset != "balanced" && preset != "quality" && !preset.StartsWith("custom:", StringComparison.Ordinal))
                    throw new ArgumentException("未知压缩预设");
            }
            catch (Exception ex)
            {
                Post("无法加入队列：" + ex.Message);
                return;
            }
            FileInfo info = new FileInfo(path);
            if (!info.Exists) { Post("保存文件不存在，已跳过"); return; }
            long size = info.Length;
            DateTime written = info.LastWriteTimeUtc;
            lock (gate)
            {
                if (stopping) { messages.Enqueue("队列已停止"); return; }
                if (!pending.Add(path)) { messages.Enqueue(UiLanguage.Text("已在队列中：", "Already queued · ", "登録済み · ", "이미 대기 중 · ") + Path.GetFileName(path)); return; }
                Job job = new Job();
                job.Path = path;
                job.Preset = preset;
                job.Size = size;
                job.Written = written;
                job.Backup = backup;
                job.Session = session;
                jobs.Enqueue(job);
                messages.Enqueue(UiLanguage.Text("已加入队列：", "Queued · ", "待機中 · ", "대기 중 · ") + Path.GetFileName(path));
                Monitor.PulseAll(gate);
            }
        }

        internal string Poll()
        {
            lock (gate) { return messages.Count == 0 ? null : messages.Dequeue(); }
        }

        internal void Stop()
        {
            lock (gate)
            {
                stopping = true;
                while (jobs.Count != 0) pending.Remove(jobs.Dequeue().Path);
                Monitor.PulseAll(gate);
            }
        }

        private void Post(string message)
        {
            lock (gate) { messages.Enqueue(message); }
        }

        private void Run()
        {
            try
            {
                while (true)
                {
                    Job job;
                    lock (gate)
                    {
                        while (!stopping && jobs.Count == 0) Monitor.Wait(gate);
                        if (stopping) break;
                        job = jobs.Dequeue();
                    }
                    if (job.Path == null)
                    {
                        try
                        {
                            string status;
                            string engine = Binding.Resolve(SelectedProgram, out status);
                            if (engine == null) { StopWorker(); Post(status); continue; }
                            IntPtr handle = Connect(engine);
                            CloseHandle(handle);
                            Post(UiLanguage.Text("连接成功 · ", "Connected · ", "接続成功 · ", "연결 성공 · ") + status);
                        }
                        catch (Exception ex) { Post(UiLanguage.Text("主程序连接失败：", "Connection failed · ", "接続失敗 · ", "연결 실패 · ") + ex.Message); }
                        continue;
                    }
                    try { ProcessJob(job); }
                    catch (SkipJob ex) { Post(UiLanguage.Text("跳过：", "Skipped · ", "スキップ · ", "건너뜀 · ") + Path.GetFileName(job.Path) + " — " + ex.Message); }
                    catch (Exception ex)
                    {
                        Post((stopping ? UiLanguage.Text("已停止：", "Stopped · ", "停止 · ", "중지 · ") : UiLanguage.Text("处理失败：", "Failed · ", "失敗 · ", "실패 · ")) + Path.GetFileName(job.Path) + " — " + ex.Message);
                    }
                    finally { lock (gate) { pending.Remove(job.Path); } }
                }
            }
            finally { StopWorker(); }
        }

        private void CheckRunning()
        {
            if (stopping) throw new InvalidOperationException("队列已停止");
        }

        private string FindGameRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(Path.GetFullPath(pluginDirectory));
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "BepInEx"))) return dir.FullName;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("无法从插件目录定位游戏的 BepInEx 根目录");
        }

        private static void CopyStream(Stream source, string destination)
        {
            byte[] buffer = new byte[65536];
            using (FileStream output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                int count;
                while ((count = source.Read(buffer, 0, buffer.Length)) != 0) output.Write(buffer, 0, count);
                output.Flush();
            }
        }

        private static string Hash(Stream stream)
        {
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        private static string HashFile(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return Hash(stream);
        }

        private static void CheckPng(Stream stream)
        {
            byte[] header = new byte[PngSignature.Length];
            int total = 0;
            while (total < header.Length)
            {
                int read = stream.Read(header, total, header.Length - total);
                if (read == 0) break;
                total += read;
            }
            if (total != header.Length) throw new IOException("PNG 文件过短");
            for (int i = 0; i < header.Length; ++i)
                if (header[i] != PngSignature[i]) throw new IOException("文件不是 PNG");
            stream.Position = 0;
        }

        private static void RejectLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("为避免覆盖链接目标，已跳过链接文件");
        }

        private static void TryDelete(string path)
        {
            if (path == null) return;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static string NewBackupPath(string directory, string source)
        {
            return Path.Combine(directory, Guid.NewGuid().ToString("N") + ".png");
        }

        private static void WriteBackupInfo(string backup, string source, string hash, string preset)
        {
            using (FileStream stream = new FileStream(backup + ".txt", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.WriteLine("Source: " + source);
                writer.WriteLine("UTC: " + DateTime.UtcNow.ToString("o"));
                writer.WriteLine("SHA256: " + hash);
                writer.WriteLine("Preset: " + preset);
            }
        }

        private static IntPtr LockForReplace(string path)
        {
            // A native handle keeps writes out while still allowing ReplaceFileW.
            IntPtr handle = CreateFile(path, 0x80000000u, 5, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (handle == InvalidHandle) throw new Win32Exception(Marshal.GetLastWin32Error());
            return handle;
        }

        private static void ReplaceAtomic(string destination, string replacement, string backup)
        {
            if (!ReplaceFile(destination, replacement, backup, 0, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        private void ProcessJob(Job job)
        {
            CheckRunning();
            string root = FindGameRoot();
            string status;
            string engine = Binding.Resolve(SelectedProgram, out status);
            if (engine == null) throw new FileNotFoundException(status);
            string work = Path.Combine(Path.Combine(root, "CardTexTool"), "Work");
            Directory.CreateDirectory(work);
            string id = Guid.NewGuid().ToString("N");
            string snapshot = Path.Combine(work, id + ".input.png");
            string output = Path.Combine(work, id + ".output.png");
            // ReplaceFileW requires the replacement on the destination volume.
            // Temporary names deliberately do not end in .png.
            string localPrefix = Path.Combine(Path.GetDirectoryName(job.Path), ".cardtextool-" + id);
            string localStage = localPrefix + ".swap";
            string localBackup = localPrefix + ".previous.bak";
            string snapshotHash;
            DateTime originalWriteTime;
            long originalLength;
            string savedBackup = null;
            string label = Path.GetFileName(job.Path);
            try
            {
                RejectLink(job.Path);
                using (FileStream source = new FileStream(job.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    CheckPng(source);
                    originalLength = source.Length;
                    originalWriteTime = File.GetLastWriteTimeUtc(job.Path);
                    CopyStream(source, snapshot);
                }
                if (originalLength != job.Size || originalWriteTime != job.Written)
                    throw new SkipJob("排队期间卡片已变更");
                snapshotHash = HashFile(snapshot);
                Confirm(job);
                Post(UiLanguage.Text("正在压缩：", "Compressing · ", "圧縮中 · ", "압축 중 · ") + label);
                SendJob(engine, job.Preset, snapshot, output, label);
                CheckRunning();
                RejectLink(output);
                long outputLength;
                string outputHash;
                using (FileStream compressed = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    CheckPng(compressed);
                    outputLength = compressed.Length;
                    outputHash = Hash(compressed);
                }
                if (outputLength >= originalLength)
                {
                    Post(UiLanguage.Text("压缩后未缩小，已保留原卡：", "No reduction. Original kept · ", "縮小なし。元カードを保持 · ", "용량 변화 없음. 원본 유지 · ") + label);
                    return;
                }

                using (FileStream compressed = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read))
                    CopyStream(compressed, localStage);
                if (HashFile(localStage) != outputHash) throw new IOException("替换暂存校验失败，已保留原卡");

                RejectLink(job.Path);
                // Deny writes while checking and replacing. The replacement backup
                // detects a concurrent rename of the destination.
                IntPtr originalLock = LockForReplace(job.Path);
                try
                {
                    using (FileStream current = new FileStream(job.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (current.Length != originalLength || File.GetLastWriteTimeUtc(job.Path) != originalWriteTime || Hash(current) != snapshotHash)
                            throw new IOException("原卡在压缩期间已变更，已保留原卡");
                    }
                    CheckRunning();
                    string backupDirectory = Path.Combine(Path.Combine(root, "CardTexTool"), "Backups");
                    if (job.Backup)
                    {
                        Directory.CreateDirectory(backupDirectory);
                        savedBackup = NewBackupPath(backupDirectory, job.Path);
                        using (FileStream original = new FileStream(snapshot, FileMode.Open, FileAccess.Read, FileShare.Read))
                            CopyStream(original, savedBackup);
                        if (HashFile(savedBackup) != snapshotHash) throw new IOException("备份校验失败，未替换原卡");
                        WriteBackupInfo(savedBackup, job.Path, snapshotHash, job.Preset);
                    }
                    CheckRunning();
                    try { ReplaceAtomic(job.Path, localStage, localBackup); }
                    catch (Exception ex)
                    {
                        if (File.Exists(localBackup))
                            throw new IOException("替换失败，可能的原文件保留在 " + localBackup + "。" + ex.Message, ex);
                        throw;
                    }
                }
                finally { CloseHandle(originalLock); }

                // ReplaceFileW also saves the file actually found at the destination.
                // Keep that file until both sides have been checked.
                string replacedHash;
                try { replacedHash = HashFile(localBackup); }
                catch (Exception ex) { throw new IOException("替换后的原文件需人工检查，保留在 " + localBackup + "。" + ex.Message, ex); }
                if (replacedHash != snapshotHash)
                {
                    string rescueDir = Path.Combine(Path.Combine(root, "CardTexTool"), "Backups");
                    Directory.CreateDirectory(rescueDir);
                    string rescue = NewBackupPath(rescueDir, job.Path);
                    try
                    {
                        using (FileStream unexpected = new FileStream(localBackup, FileMode.Open, FileAccess.Read, FileShare.Read))
                            CopyStream(unexpected, rescue);
                        if (HashFile(rescue) != replacedHash) throw new IOException("冲突备份校验失败");
                        IntPtr installedLock = LockForReplace(job.Path);
                        try
                        {
                            if (HashFile(job.Path) != outputHash) throw new IOException("目标再次变更，未自动恢复");
                            ReplaceAtomic(job.Path, localBackup, null);
                        }
                        finally { CloseHandle(installedLock); }
                    }
                    catch (Exception ex) { throw new IOException("发现并发变更，请检查 " + localBackup + " 和 " + rescue + "。" + ex.Message, ex); }
                    throw new IOException("发现并发变更，已恢复目标。变更前备份：" + rescue);
                }
                try
                {
                    if (HashFile(job.Path) != outputHash) throw new IOException("目标内容已再次变更");
                }
                catch (Exception ex) { throw new IOException("替换后校验失败，原文件保留在 " + localBackup + "。" + ex.Message, ex); }
                TryDelete(localBackup);
                double reduction = 100.0 * (originalLength - outputLength) / originalLength;
                Post(UiLanguage.Text("完成：", "Done · ", "完了 · ", "완료 · ") + label + UiLanguage.Text("（", " (", " (", " (") + (originalLength / 1048576.0).ToString("F2") + " → " + (outputLength / 1048576.0).ToString("F2") + UiLanguage.Text(" MiB，减少 ", " MiB, saved ", " MiB、削減 ", " MiB, 절약 ") + reduction.ToString("F1") + UiLanguage.Text("%）", "%)", "%)", "%)") + (savedBackup == null ? UiLanguage.Text("，本次未保留原卡", ", no backup", "、バックアップなし", ", 백업 없음") : UiLanguage.Text("，备份：", ", backup · ", "、バックアップ · ", ", 백업 · ") + Path.GetFileName(savedBackup)));
            }
            finally
            {
                TryDelete(snapshot);
                TryDelete(output);
                TryDelete(localStage);
                // Never remove a replacement backup on a failure path.
            }
        }

        private void StartWorker(string engine)
        {
            StopWorker();
            pipeName = "KKCardTexTool-" + Guid.NewGuid().ToString("N");
            ProcessStartInfo info = new ProcessStartInfo();
            info.FileName = engine;
            info.Arguments = "--pipe " + pipeName;
            info.WorkingDirectory = Path.GetDirectoryName(engine);
            info.UseShellExecute = false;
            info.EnvironmentVariables["KKCARD_WORKER_CACHE"] = Path.Combine(Path.Combine(FindGameRoot(), "CardTexTool"), "TextureHashes");
            info.CreateNoWindow = true;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            worker = Process.Start(info);
            runningEngine = engine;
            if (worker == null) throw new IOException("后台程序启动失败");
        }

        private void StopWorker()
        {
            Process old = worker;
            worker = null;
            if (old == null) return;
            try { if (!old.HasExited) old.Kill(); } catch { }
            try { old.Dispose(); } catch { }
        }

        private bool WorkerExited()
        {
            try { return worker == null || worker.HasExited; } catch { return true; }
        }

        private IntPtr Connect(string engine)
        {
            if (WorkerExited() || !String.Equals(engine, runningEngine, StringComparison.OrdinalIgnoreCase)) StartWorker(engine);
            Stopwatch timer = Stopwatch.StartNew();
            int restarts = 0;
            while (timer.ElapsedMilliseconds < 30000)
            {
                CheckRunning();
                if (WorkerExited())
                {
                    if (++restarts > 1) throw new IOException("后台程序提前退出");
                    StartWorker(engine);
                }
                IntPtr handle = CreateFile("\\\\.\\pipe\\" + pipeName, 0xC0000000u, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (handle != InvalidHandle) return handle;
                int error = Marshal.GetLastWin32Error();
                if (error != 2 && error != 231) throw new Win32Exception(error);
                Thread.Sleep(50);
            }
            throw new TimeoutException("连接后台程序超时");
        }

        private static string Encode(string value) { return Convert.ToBase64String(Utf8.GetBytes(value)); }
        private static string Decode(string value) { return Utf8.GetString(Convert.FromBase64String(value)); }

        private void SendJob(string engine, string preset, string input, string output, string label)
        {
            IntPtr pipe = InvalidHandle;
            bool completed = false;
            try
            {
                pipe = Connect(engine);
                bool custom = preset.StartsWith("custom:", StringComparison.Ordinal);
                string command = custom ? "C2\tcustom" : "C1\t" + preset;
                command += "\t" + Encode(input) + "\t" + Encode(output);
                if (custom) command += "\t" + Encode(preset.Substring(7));
                byte[] request = Utf8.GetBytes(command + "\n");
                if (request.Length > 32768) throw new IOException("请求路径过长");
                int written;
                if (!WriteFile(pipe, request, request.Length, out written, IntPtr.Zero) || written != request.Length)
                    throw new IOException("发送压缩请求失败", new Win32Exception(Marshal.GetLastWin32Error()));
                byte[] buffer = new byte[4096];
                using (MemoryStream line = new MemoryStream())
                {
                    Stopwatch inactivity = Stopwatch.StartNew();
                    while (true)
                    {
                        CheckRunning();
                        int available;
                        if (!PeekNamedPipe(pipe, IntPtr.Zero, 0, IntPtr.Zero, out available, IntPtr.Zero))
                            throw new IOException("后台连接已断开", new Win32Exception(Marshal.GetLastWin32Error()));
                        if (available == 0)
                        {
                            if (WorkerExited()) throw new IOException("后台程序提前退出");
                            if (inactivity.ElapsedMilliseconds > 1800000) throw new TimeoutException("后台程序长时间无响应");
                            Thread.Sleep(50);
                            continue;
                        }
                        int read;
                        if (!ReadFile(pipe, buffer, Math.Min(available, buffer.Length), out read, IntPtr.Zero) || read <= 0)
                            throw new IOException("读取后台消息失败", new Win32Exception(Marshal.GetLastWin32Error()));
                        inactivity.Reset();
                        inactivity.Start();
                        for (int i = 0; i < read; ++i)
                        {
                            if (buffer[i] != 10)
                            {
                                if (line.Length >= 65536) throw new IOException("后台消息过长");
                                line.WriteByte(buffer[i]);
                                continue;
                            }
                            string message = Utf8.GetString(line.ToArray()).TrimEnd('\r');
                            line.SetLength(0);
                            string[] parts = message.Split('\t');
                            if (parts.Length == 3 && parts[0] == "P")
                            {
                                int percent;
                                if (!Int32.TryParse(parts[1], out percent) || percent < 0 || percent > 100)
                                    throw new IOException("后台进度格式错误");
                                Post(label + " " + percent + "% " + Decode(parts[2]));
                            }
                            else if (parts.Length == 2 && (parts[0] == "OK" || parts[0] == "ERR"))
                            {
                                string detail = Decode(parts[1]);
                                completed = true;
                                if (parts[0] == "ERR")
                                {
                                    if (detail == "全部贴图均已处理，已保留原卡" || detail == "卡片没有可压缩的 MaterialEditor 贴图" ||
                                        detail == "压缩后没有体积收益，已保留原卡") throw new SkipJob(UiLanguage.SkipReason(detail));
                                    throw new IOException(detail);
                                }
                                return;
                            }
                            else throw new IOException("后台消息格式错误");
                        }
                    }
                }
            }
            finally
            {
                if (pipe != InvalidHandle) CloseHandle(pipe);
                // A broken exchange may leave the worker busy with a stale request.
                if (!completed) StopWorker();
            }
        }

        private static readonly IntPtr InvalidHandle = new IntPtr(-1);
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", EntryPoint = "ReplaceFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReplaceFile(string replaced, string replacement, string backup, uint flags, IntPtr exclude, IntPtr reserved);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadFile(IntPtr handle, byte[] buffer, int size, out int read, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WriteFile(IntPtr handle, byte[] buffer, int size, out int written, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PeekNamedPipe(IntPtr handle, IntPtr buffer, int size, IntPtr read, out int available, IntPtr remaining);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
