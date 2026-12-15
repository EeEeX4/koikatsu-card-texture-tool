using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;

namespace KoiCardTexTool
{
    // One card only. Workers hand off detached ARGB bitmaps to the serial budget pass.
    // Admission order affects performance only. A miss decodes the immutable source again.
    internal sealed class RetrySources(long limit) : IDisposable
    {
        readonly Dictionary<int, Bitmap> retained = new();
        long bytes;
        internal int Hits { get; private set; }
        internal int DirectPngTrials;

        internal sealed class Owner(Bitmap image) : IDisposable
        {
            internal Bitmap Image = image;
            public void Dispose() => Image?.Dispose();
        }

        internal void Offer(int offset, Owner owner)
        {
            var image = owner.Image;
            if (image.PixelFormat != PixelFormat.Format32bppArgb) return;
            long size = 4L * image.Width * image.Height;
            lock (retained)
            {
                if (size > limit - bytes || !retained.TryAdd(offset, image)) return;
                bytes += size;
                owner.Image = null;
            }
        }

        internal Bitmap Take(int offset)
        {
            lock (retained)
            {
                if (!retained.Remove(offset, out var image)) return null;
                bytes -= 4L * image.Width * image.Height;
                Hits++;
                return image;
            }
        }

        public void Dispose()
        {
            lock (retained)
            {
                foreach (var image in retained.Values) image.Dispose();
                retained.Clear();
                bytes = 0;
            }
        }
    }
}
