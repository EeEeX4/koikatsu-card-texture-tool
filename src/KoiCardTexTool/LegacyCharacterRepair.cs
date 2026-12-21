using System;
using System.IO;
using System.Linq;

namespace KoiCardTexTool;

public static class LegacyCharacterRepair
{
    // A false result means no length mismatch. Never publish over an existing file.
    public static bool SaveCopy(string input, string output)
    {
        if (!Path.GetExtension(output).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a PNG output path.");
        byte[] bytes = Repair(File.ReadAllBytes(input));
        if (bytes == null) return false;
        CardOutput.Write(output, new CardWritePlan(bytes), null, null, overwrite: false);
        return true;
    }

    internal static byte[] Repair(byte[] b)
    {
        static void Check(bool ok)
        {
            if (!ok) throw new InvalidDataException("Unsupported layout or incomplete data. No changes made.");
        }
        int png = Card.PngEnd(b);
        Check(png > 0);
        using var stream = new MemoryStream(b, false);
        using var reader = new BinaryReader(stream);
        stream.Position = png;
        Check(reader.ReadInt32() == 100 && reader.ReadString() == "【KoiKatuChara】");
        reader.ReadString();
        int face = reader.ReadInt32();
        Check(face >= 0 && face <= stream.Length - stream.Position);
        stream.Position += face;
        int size = reader.ReadInt32();
        int header = (int)stream.Position;
        Check(size > 0 && size <= b.Length - header - 8);
        int limit = header + size;
        Check(MP.Skip(b, header, limit) == limit);
        int p = header;
        var table = ((MMap)MP.Read(b, ref p)).Get("lstInfo") as MArr;
        Check(table != null && p == limit);
        long declared = BitConverter.ToInt64(b, limit);
        int start = limit + 8, actual = b.Length - start;
        if (declared == actual) return null;
        Check(declared > 0 && declared <= int.MaxValue);

        // Establish the original layout independently of the stale total.
        int cursor = 0, at = -1, oldSize = 0;
        foreach (var block in table.Items.Cast<MMap>().OrderBy(x => (long)x.Get("pos")))
        {
            Check(block.Keys.Distinct().Count() == block.Keys.Count);
            int length = checked((int)(long)block.Get("size"));
            Check(length >= 0 && (long)block.Get("pos") == cursor);
            if (block.Get("name") as string == "KKEx")
            {
                Check(at < 0 && block.Get("version") as string == "3" && length > 0);
                at = checked(start + cursor);
                oldSize = length;
            }
            cursor = checked(cursor + length);
        }
        Check(at >= start && at < b.Length && (cursor == declared || cursor == actual));
        // The entire difference must be accounted for by one complete KKEx object.
        int delta = actual - cursor;
        Check(MP.Skip(b, at, b.Length) - at == oldSize + delta);
        if (delta == 0) BitConverter.GetBytes((long)actual).CopyTo(b, limit);
        else b = CardHeader.UpdateAt(b, header, at, delta);

        var doc = CardDocument.Open(b);
        Check(doc.DictionaryMap?.Keys.Count > 0);
        CardDiagnostics.VerifyBindings(b, doc);
        Check(TextureVerifier.Verify(doc.DictionaryMap, null, null, out _));
        return b;
    }
}
