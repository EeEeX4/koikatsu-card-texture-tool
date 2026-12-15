namespace KoiCardTexTool
{
    // A single texture worker owns each instance. Aggregate in dictionary order after the loop.
    internal sealed class TextureMetrics
    {
        internal int AreaUsed, SharpUsed, Denoised, DirtSeen, JpegUsed;
        internal long JpegSaved;
        internal int NRecomp, NPack, GraySkippedColor;
        internal double TInflate, TFilter, TDeflate;
        internal long TDeflateBytes;

        internal void Add(TextureMetrics other)
        {
            AreaUsed += other.AreaUsed;
            SharpUsed += other.SharpUsed;
            Denoised += other.Denoised;
            DirtSeen += other.DirtSeen;
            JpegUsed += other.JpegUsed;
            JpegSaved += other.JpegSaved;
            NRecomp += other.NRecomp;
            NPack += other.NPack;
            GraySkippedColor += other.GraySkippedColor;
            TInflate += other.TInflate;
            TFilter += other.TFilter;
            TDeflate += other.TDeflate;
            TDeflateBytes += other.TDeflateBytes;
        }
    }
}
