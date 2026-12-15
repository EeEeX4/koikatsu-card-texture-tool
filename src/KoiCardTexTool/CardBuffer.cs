using System;
using System.IO;

namespace KoiCardTexTool
{
    // Metadata parser input. Only the read-back pass uses a seekable file window.
    // BinRef offsets from that pass are compared before the file is closed, never materialized.
    internal readonly struct CardBuffer
    {
        internal readonly byte[] Bytes;
        readonly Window window;
        internal int Length => Bytes?.Length ?? window.Length;
        internal CardBuffer(byte[] bytes) { Bytes = bytes; window = null; }
        internal CardBuffer(Stream file) { Bytes = null; window = new Window(file); }
        internal byte this[int index] => Bytes != null ? Bytes[index] : window.Read(index, 1)[0];
        internal ReadOnlySpan<byte> Slice(int offset, int count) =>
            Bytes != null ? Bytes.AsSpan(offset, count) : window.Read(offset, count);

        sealed class Window
        {
            readonly Stream source;
            internal readonly int Length;
            readonly byte[] buffer = new byte[16 * 1024];
            int start, valid;

            internal Window(Stream file)
            {
                source = file;
                Length = checked((int)file.Length);
            }

            internal ReadOnlySpan<byte> Read(int at, int count)
            {
                if (at < 0 || count < 0 || count > Length - at)
                    throw new InvalidDataException("临时文件数据越界");
                if (count > buffer.Length)
                {
                    // Only strings need contiguous bytes. Binary values are skipped by length.
                    var text = new byte[count];
                    source.Position = at;
                    source.ReadExactly(text);
                    return text;
                }
                if (at < start || at - start > valid - count)
                {
                    source.Position = start = at;
                    valid = Math.Min(buffer.Length, Length - at);
                    source.ReadExactly(buffer, 0, valid);
                }
                return buffer.AsSpan(at - start, count);
            }
        }
    }
}
