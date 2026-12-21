using System;
using System.Collections.Generic;
using System.IO;

namespace KoiCardTexTool
{
    internal static class CardDiagnostics
    {
        internal sealed record Result(int Code, int? Textures = null, int Declared = 0, int Actual = 0,
                                      string Error = null, int? FileErrorCode = null);

        internal static int Run(string input, string destination, Action<string> log) =>
            Inspect(input, destination, log).Code;

        // 0 = passed or saved, 3 = length correction available, 4 = invalid, 5 = cancelled, 7 = I/O error.
        internal static Result Inspect(string input, string destination, Action<string> log, Func<bool> cancel = null)
        {
            try
            {
                if (destination != null && (CardOutput.Same(input, destination) || File.Exists(destination) ||
                    !Path.GetExtension(destination).Equals(".png", StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("请指定一个不存在的 .png 输出文件，不能覆盖原卡或已有文件");

                if (cancel?.Invoke() == true) throw new OperationCanceledException();
                var bytes = File.ReadAllBytes(input);
                if (cancel?.Invoke() == true) throw new OperationCanceledException();
                var doc = CardDocument.Inspect(bytes);
                var dictionary = doc.DictionaryMap;
                if (dictionary == null)
                {
                    if (doc.StaleLengthField != null || destination != null)
                        throw new InvalidDataException("缺少可复核的 MaterialEditor 贴图字典");
                    log("卡片外层结构通过，未识别到 MaterialEditor 贴图字典");
                    return new Result(0);
                }

                int count = dictionary.Keys.Count;
                VerifyBindings(bytes, doc);
                if (!TextureVerifier.Verify(dictionary, null, cancel, out string detail))
                    throw new InvalidDataException(detail);
                if (doc.StaleLengthField is not int offset)
                {
                    if (destination != null) throw new InvalidDataException("未发现可修正的服装卡长度，未创建文件");
                    log("结构与贴图引用检查通过，" + detail);
                    return new Result(0, count);
                }

                if (dictionary.Keys.Count == 0) throw new InvalidDataException("空贴图字典，无法确认修复条件");
                int actual = bytes.Length - offset - 4;
                log($"服装卡 KKEx 声明 {BitConverter.ToInt32(bytes, offset)} 字节，实际 {actual} 字节。{detail}");
                if (destination == null)
                {
                    log("可用 repair-length 另存副本。检查不会修复已丢失的数据。");
                    return new Result(3, count, BitConverter.ToInt32(bytes, offset), actual);
                }
                var plan = new CardWritePlan(bytes);
                plan.Replace(offset, offset + 4, BitConverter.GetBytes(actual));
                CardOutput.Write(destination, plan, cancel, doc.CheckLengthRepair, overwrite: false);
                log("已另存副本，仅更新 KKEx 长度字段。原卡未改动。");
                return new Result(0, count, BitConverter.ToInt32(bytes, offset), actual);
            }
            catch (OperationCanceledException)
            {
                log("已取消");
                return new Result(5);
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or
                OverflowException or ArgumentException or IndexOutOfRangeException)
            {
                log("结构检查未通过：" + ex.Message);
                return new Result(4, Error: ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log("文件操作失败：" + ex.Message);
                return new Result(7, Error: ex.Message, FileErrorCode: ex.HResult);
            }
        }

        internal static void VerifyBindings(byte[] bytes, CardDocument document)
        {
            int p = document.Field("MaterialTexturePropertyList");
            if (p < 0 || bytes[p] == 0xc0) return;
            var bin = (BinRef)MP.Read(bytes, ref p);
            int start = bin.Off;
            var bindings = (MArr)MP.Read(bytes, ref start);
            var ids = new HashSet<object>(document.DictionaryMap.Keys);
            foreach (var row in bindings.Items)
            {
                if (row is not MMap fields) throw new InvalidDataException("绑定条目格式不支持");
                if (fields.Keys.FindAll(key => key as string == "TexID").Count > 1)
                    throw new InvalidDataException("绑定条目有重复的 TexID");
                var id = fields.Get("TexID");
                if (id != null && !ids.Contains(id))
                    throw new InvalidDataException("绑定指向不存在的贴图 ID " + id);
            }
        }
    }
}
