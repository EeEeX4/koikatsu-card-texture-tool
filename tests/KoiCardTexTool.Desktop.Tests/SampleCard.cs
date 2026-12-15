using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using KoiCardTexTool;

internal static class SampleCard
{
    // A synthetic coordinate with one referenced, non-uniform colour texture.
    internal static byte[] Create(int width = 180, int height = 120, byte[] texture = null)
    {
        using var image = new Bitmap(width, height);
        var random = new Random(42);
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                image.SetPixel(x, y, Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)));
        using var pixels = new MemoryStream();
        image.Save(pixels, ImageFormat.Png);
        static byte[] Str(string value) => [0xd9, (byte)value.Length, .. Encoding.ASCII.GetBytes(value)];
        byte[] dictionary = [0x81, 1, .. MP.Bin32(texture ?? pixels.ToArray())];
        byte[] bindings = [0x91, 0x82, .. Str("TexID"), 1, .. Str("Property"), .. Str("MainTex")];
        byte[] plugin = [0x81, .. Str("com.deathweasel.bepinex.materialeditor"), 0x92, 0, 0x82,
            .. Str("TextureDictionary"), .. MP.Bin32(dictionary),
            .. Str("MaterialTexturePropertyList"), .. MP.Bin32(bindings)];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write(pixels.ToArray());
        writer.Write(100);
        writer.Write("【KoiKatuClothes】");
        writer.Write("0.0.0");
        writer.Write("Desktop test");
        writer.Write(1);
        writer.Write((byte)0x80);
        writer.Write("KKEx");
        writer.Write(3);
        writer.Write(plugin.Length);
        writer.Write(plugin);
        return stream.ToArray();
    }
}
