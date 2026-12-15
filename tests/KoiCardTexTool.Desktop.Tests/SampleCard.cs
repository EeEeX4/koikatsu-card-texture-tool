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
        return Pack(pixels.ToArray(), texture ?? pixels.ToArray());
    }

    // Distinct swatches make selection, alpha and stale thumbnails visible in UI snapshots.
    internal static byte[] Swatch(int index)
    {
        using var bitmap = new Bitmap(640 + index * 16, 320 + index * 8);
        var random = new Random(index);
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
        {
            int grain = random.Next(14);
            int band = (x / 42 + y / 42) % 2;
            double wave = Math.Sin(x * .07 + Math.Sin(y * .05) * 4);
            var color = index switch
            {
                0 => Color.FromArgb(32 + grain + band * 32, 90 + grain + band * 48, 92 + grain + band * 40),
                1 => Color.FromArgb(195 + grain + (int)(wave * 40), 119 + grain, 91 + grain),
                2 => Color.FromArgb(130 + (int)(wave * 70), 130 + grain + band * 48, 237 + grain),
                _ => Color.FromArgb((x + y) % 45 < 9 || (x - y + 900) % 45 < 9 ? 255 : 0, 32, 72, 86)
            };
            bitmap.SetPixel(x, y, color);
        }
        using var output = new MemoryStream();
        bitmap.Save(output, index == 1 ? ImageFormat.Jpeg : ImageFormat.Png);
        return output.ToArray();
    }

    internal static byte[] Landscape(int index)
    {
        using var bitmap = new Bitmap(320, 400);
        using var canvas = Graphics.FromImage(bitmap);
        canvas.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var colors = new[] { 0x347B93, 0xDE8560, 0x509788, 0x8879AD, 0xC79553, 0x516FA4 };
        var color = Color.FromArgb(colors[(index - 1) % colors.Length] | unchecked((int)0xff000000));
        canvas.Clear(color);
        using var sun = new System.Drawing.SolidBrush(Color.FromArgb(255, 240, 199));
        canvas.FillEllipse(sun, 36 + index * 41 % 150, 48 + index % 3 * 30, 100, 100);
        for (int k = 0; k < 4; k++)
        {
            using var brush = new System.Drawing.SolidBrush(Color.FromArgb(100 + k * 20, k == 0 ? Color.White : Color.MidnightBlue));
            int x = (k + index) % 2 == 0 ? -370 : -80;
            canvas.FillEllipse(brush, x, 150 + 52 * k - index * 2, 700, 450);
        }
        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Png);
        return output.ToArray();
    }

    internal static byte[] Pack(byte[] cover, params byte[][] textures)
    {
        if (textures.Length is < 1 or > 9) throw new ArgumentOutOfRangeException(nameof(textures));
        static byte[] Str(string value) => [0xd9, (byte)value.Length, .. Encoding.ASCII.GetBytes(value)];
        using var dictionary = new MemoryStream();
        using var bindings = new MemoryStream();
        dictionary.WriteByte((byte)(0x80 + textures.Length));
        bindings.WriteByte((byte)(0x90 + textures.Length + (textures.Length == 4 ? 1 : 0)));
        for (byte slot = 0; slot < textures.Length; slot++)
        {
            byte id = (byte)(slot + 1);
            dictionary.WriteByte(id);
            dictionary.Write(MP.Bin32(textures[slot]));
            if (textures.Length == 1)
                bindings.Write([0x82, .. Str("TexID"), id, .. Str("Property"), .. Str("MainTex")]);
            else
                bindings.Write([0x84, .. Str("TexID"), id, .. Str("Property"),
                    .. Str(slot switch { 2 => "NormalMap", 3 => "AlphaMask", _ => "MainTex" }),
                    .. Str("ObjectType"), 1, .. Str("Slot"), (byte)(slot < 2 ? slot : slot + 2)]);
        }
        if (textures.Length == 4)
            bindings.Write([0x84, .. Str("TexID"), 1, .. Str("Property"), .. Str("MainTex"),
                .. Str("ObjectType"), 1, .. Str("Slot"), 6]);
        byte[] plugin = [0x81, .. Str("com.deathweasel.bepinex.materialeditor"), 0x92, 0, 0x82,
            .. Str("TextureDictionary"), .. MP.Bin32(dictionary.ToArray()),
            .. Str("MaterialTexturePropertyList"), .. MP.Bin32(bindings.ToArray())];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write(cover);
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
