// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Security.Cryptography;
using PSTFileFormat;
using Utilities;

public sealed class RecoveryAndOstTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "pst-recover-" + Guid.NewGuid().ToString("N"));
    public RecoveryAndOstTests() => Directory.CreateDirectory(dir);
    string P(string n) => Path.Combine(dir, n);
    public void Dispose() => Directory.Delete(dir, true);
    string Make()
    {
        string path = P("source.pst");
        using var file = PSTFile.Create(path);
        file.BeginSavingChanges();
        for (int i = 0; i < 50; i++)
        {
            var folder = file.TopOfPersonalFolders.CreateChildFolder("Folder " + i, FolderItemTypeName.Note);
            var m = MessageObject.CreateNewMessage(file, FolderItemTypeName.Note, folder.NodeID);
            m.PC.SetStringProperty(PropertyID.PidTagSubject, "Hello 日本 " + i);
            m.SaveChanges(); folder.AddMessage(m); folder.SaveChanges();
        }
        file.EndSavingChanges(); return path;
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadsModernOstWithMultipleIndexLevelsAndCompression(bool compressed)
    {
        string source = Make(), ost = P("modern.ost"); Unicode4KFixture.Convert(source, ost, compressed);
        byte[] hash = SHA256.HashData(File.ReadAllBytes(ost));
        using (var file = new PSTFile(ost, FileAccess.Read))
        {
            Assert.True(file.IsOST); Assert.True(file.IsUnicode4K);
            Assert.Equal(51, file.TopOfPersonalFolders.GetChildFolders().Count);
            var folder = file.TopOfPersonalFolders.FindChildFolder("Folder 49");
            Assert.Equal("Hello 日本 49", folder.GetMessage(0).PC.GetStringProperty(PropertyID.PidTagSubject));
            Assert.Throws<InvalidOperationException>(() => file.BeginSavingChanges());
        }
        Assert.Throws<NotSupportedException>(() => new PSTFile(ost));
        using var recovery = PSTFile.OpenForRecovery(ost);
        recovery.ValidateBlocks(); Assert.Empty(recovery.RecoveryReport.Issues);
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(ost)));
    }

    [Fact]
    public void ModernBlockIndexSeparatesExpandedSizeFromReferenceCount()
    {
        string source = Make(), ost = P("index-layout.ost");
        Unicode4KFixture.Convert(source, ost);
        using var legacy = new PSTFile(source, FileAccess.Read);
        using var modern = new PSTFile(ost, FileAccess.Read);
        var original = legacy.FindBlockEntryByBlockID(legacy.FindNodeEntryByNodeID(0x21).bidData.Value);
        var converted = modern.FindBlockEntryByBlockID(original.BREF.bid.Value);
        Assert.Equal(original.cb, converted.cbInflated);
        Assert.Equal(original.cRef, converted.cRef);
        Assert.True(converted.cb < converted.cbInflated);
        Assert.Equal((ushort)0, original.cbInflated);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoversHeaderChecksumAndDetachedIndexLeavesWithoutChangingSource(bool bbt)
    {
        string source = Make(); ulong root;
        using (var file = new PSTFile(source, FileAccess.Read)) root = bbt ? file.Header.root.BREFBBT.ib : file.Header.root.BREFNBT.ib;
        byte[] bytes = File.ReadAllBytes(source); bytes[4] ^= 0x01; bytes[(int)root + 10] ^= 0x01; File.WriteAllBytes(source, bytes);
        Assert.Throws<InvalidChecksumException>(() => new PSTFile(source, FileAccess.Read));
        using (var normal = PSTFile.OpenForRecovery(source))
            Assert.Equal(0, bbt ? normal.RecoveryReport.IndexedBlocks : normal.RecoveryReport.IndexedNodes);
        using (var recovered = PSTFile.OpenForRecovery(source, true))
        {
            recovered.ValidateBlocks();
            Assert.True(recovered.RecoveryReport.ScannedDetachedPages);
            Assert.Contains(recovered.RecoveryReport.Issues, i => i.Code == "HEADER_CRC");
            Assert.Equal(50, recovered.EnumerateNodes().Count(n => n.nid.nidType == NodeTypeName.NID_TYPE_NORMAL_MESSAGE));
        }
        Assert.Equal(bytes, File.ReadAllBytes(source));
    }
    [Fact]
    public void ModernHeapAddressesUseFourteenBitItemAndNineteenBitBlockShift()
    {
        string source = Make(), ost = P("heaps.ost"); Unicode4KFixture.Convert(source, ost);
        using var file = new PSTFile(ost, FileAccess.Read);
        var large = new HeapOnNodeFirstBlockData();
        for (int i = 0; i < 3000; i++) large.HeapItems.Add(BitConverter.GetBytes((ushort)i));
        var block = new DataBlock(bCryptMethodName.NDB_CRYPT_NONE) { Data = large.GetBytes() };
        var heap = new HeapOnNode(new DataTree(file, block));
        Assert.Equal(BitConverter.GetBytes((ushort)2999), heap.GetHeapItem(new HeapID(3000u << 5)));
        var first = new HeapOnNodeFirstBlockData(); first.HeapItems.Add(new byte[] { 1, 2 });
        var second = new HeapOnNodePageBlockData(); second.HeapItems.Add(new byte[] { 3, 4 });
        var tree = new DataTree(file); tree.UpdateDataBlock(0, first.GetBytes()); tree.AddDataBlock(second.GetBytes());
        Assert.Equal(new byte[] { 3, 4 }, new HeapOnNode(tree).GetHeapItem(new HeapID((1u << 19) | 32)));
    }

    [Fact]
    public void IndexedPropertyContextsEnumerateAllLeaves()
    {
        using var file = PSTFile.Create(P("properties.pst")); file.BeginSavingChanges();
        var pc = PropertyContext.CreateNewPropertyContext(file);
        for (int i = 0; i < 700; i++) pc.SetInt32Property((PropertyID)(0x4000 + i), i);
        Assert.Equal(700, pc.GetAllProperties().Count);
        file.EndSavingChanges();
    }

    [Fact]
    public void LegacyOstIsRecognizedFromHeaderAndRemainsReadOnly()
    {
        string source = Make();
        using (var file = new PSTFile(source))
        {
            file.Header.wMagicClient = "SO"; file.Header.wVerClient = 12;
            file.Header.WriteToStream(file.BaseStream, WriterCompatibilityMode.Outlook2003RTM);
        }
        using var read = new PSTFile(source, FileAccess.Read);
        Assert.True(read.IsOST); Assert.False(read.IsUnicode4K);
        Assert.Equal(51, read.TopOfPersonalFolders.GetChildFolders().Count);
        Assert.Throws<InvalidOperationException>(() => read.BeginSavingChanges());
    }

    [Fact]
    public void UnsupportedAndTruncatedInputsReleaseFileHandles()
    {
        string path = P("bad.ost"); File.WriteAllBytes(path, new byte[20]);
        Assert.Throws<EndOfStreamException>(() => new PSTFile(path, FileAccess.Read));
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        var bytes = new byte[564]; bytes[0] = 0x21; bytes[1] = 0x42; bytes[2] = 0x44; bytes[3] = 0x4E;
        bytes[8] = 0x53; bytes[9] = 0x4F; bytes[10] = 37; File.WriteAllBytes(path, bytes);
        Assert.Throws<NotSupportedException>(() => PSTFile.OpenForRecovery(path));
    }
}
