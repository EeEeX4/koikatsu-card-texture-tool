using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace KoiCardTexTool.Tests;

public class LegacyCharacterRepairTests
{
    static byte[] Card(int padding)
    {
        var editor = Encoding.UTF8.GetBytes("com.deathweasel.bepinex.materialeditor");
        var blob = new List<byte> { 0x81, 0xd9, (byte)editor.Length };
        blob.AddRange(editor);
        blob.AddRange(new byte[] { 0x92, 0, 0x81 });
        blob.AddRange(TestCards.Str("TextureDictionary"));
        var dict = new List<byte> { 0x81, 1 };
        dict.AddRange(MP.Bin32(CardIntegrationTests.ImageBytes()));
        blob.AddRange(MP.Bin32(dict.ToArray()));
        blob.AddRange(new byte[padding]);
        return TestCards.Build(TestCards.Block("Before", new byte[] { 1 }),
            TestCards.Block("KKEx", blob.ToArray()), TestCards.Block("After", new byte[] { 2, 3 }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    public void RestoresHeaderOnly(int padding)
    {
        var original = Card(0);
        var stale = Card(padding);
        int start = TestCards.ReadTable(stale).DataStart;
        if (padding == 0) BitConverter.GetBytes(99999L).CopyTo(stale, start - 8);
        else stale = [.. stale[..start], .. original[TestCards.ReadTable(original).DataStart..]];
        Assert.Throws<InvalidDataException>(() => CardDocument.Open(stale));
        Assert.Equal(original, LegacyCharacterRepair.Repair(stale));
    }

    [Fact]
    public void SkipUnchangedAndRejectTruncation()
    {
        var valid = Card(0);
        Assert.Null(LegacyCharacterRepair.Repair(valid));
        Assert.Throws<InvalidDataException>(() => LegacyCharacterRepair.Repair(valid[..^1]));
        Assert.ThrowsAny<Exception>(() => LegacyCharacterRepair.Repair(valid[..^100]));
    }
}
