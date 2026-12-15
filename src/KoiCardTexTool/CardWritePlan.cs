using System;
using System.Collections.Generic;
using System.IO;

namespace KoiCardTexTool
{
    internal sealed class CardWritePlan
    {
        const int Chunk = 128 * 1024;
        readonly byte[] original;
        readonly List<ReadOnlyMemory<byte>> pieces = new();
        int cursor;
        internal int Length { get; private set; }

        internal CardWritePlan(byte[] original)
        {
            this.original = original;
            Length = original.Length;
        }

        internal void Replace(int start, int end, byte[] header, byte[] payload = null)
        {
            if (start < cursor || end < start || end > original.Length)
                throw new InvalidDataException("卡片写入范围重叠或越界");
            Length = checked(Length - (end - start) + header.Length + (payload?.Length ?? 0));
            if (start > cursor) pieces.Add(original.AsMemory(cursor, start - cursor));
            pieces.Add(header);
            if (payload != null) pieces.Add(payload);
            cursor = end;
        }

        IEnumerable<ReadOnlyMemory<byte>> Segments()
        {
            foreach (var piece in pieces) yield return piece;
            if (cursor < original.Length) yield return original.AsMemory(cursor);
        }

        internal void Transfer(Stream file, Func<bool> cancel)
        {
            foreach (var piece in Segments())
            {
                var remaining = piece.Span;
                while (!remaining.IsEmpty)
                {
                    if (cancel?.Invoke() == true) throw new OperationCanceledException();
                    int n = Math.Min(Chunk, remaining.Length);
                    file.Write(remaining[..n]);
                    remaining = remaining[n..];
                }
            }
            if (file.Position != Length) throw new IOException("临时文件长度不符");
        }

        internal void Compare(Stream file, Func<bool> cancel)
        {
            if (file.Length != Length) throw new IOException("临时文件长度不符");
            byte[] buffer = new byte[Chunk];
            foreach (var piece in Segments())
            {
                var remaining = piece.Span;
                while (!remaining.IsEmpty)
                {
                    if (cancel?.Invoke() == true) throw new OperationCanceledException();
                    int n = Math.Min(Chunk, remaining.Length);
                    file.ReadExactly(buffer, 0, n);
                    if (!remaining[..n].SequenceEqual(buffer.AsSpan(0, n)))
                        throw new IOException("临时文件内容与写入计划不一致");
                    remaining = remaining[n..];
                }
            }
        }
    }
}
