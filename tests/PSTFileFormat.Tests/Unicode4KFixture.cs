// SPDX-License-Identifier: LGPL-3.0-or-later
// Synthetic format fixture, NOT an Outlook-generated OST. Rebuilds the physical NDB
// with 4K pages/512-aligned blocks and zlib compression. Input heaps must be single-block.
using System.IO.Compression;
using PSTFileFormat;
using Utilities;

internal static class Unicode4KFixture
{
    public static void Convert(string source, string target, bool compress = true)
    {
        using var input = new PSTFile(source, FileAccess.Read);
        var nodes = input.EnumerateNodes().ToList();
        var blocks = new List<BlockBTreeEntry>();
        var expandedSizes = new Dictionary<ulong, ushort>();
        void Collect(BTreePage page)
        {
            if (page is BlockBTreeLeafPage leaf) blocks.AddRange(leaf.BlockEntryList);
            else foreach (var e in ((BTreeIndexPage)page).IndexEntryList)
                Collect(BTreePage.ReadFromStream(input.BaseStream, e.BREF));
        }
        Collect(input.BlockBTree.RootPage);
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite);
        output.SetLength(0x23000); output.Position = output.Length;
        foreach (var entry in blocks)
        {
            input.BaseStream.Position = (long)entry.BREF.ib;
            byte[] raw = new byte[entry.cb]; input.BaseStream.ReadExactly(raw);
            expandedSizes.Add(entry.BREF.bid.Value, (ushort)raw.Length);
            byte[] disk = raw;
            if (compress && raw.Length > 0)
            {
                using var zip = new MemoryStream();
                using (var z = new ZLibStream(zip, CompressionLevel.SmallestSize, true)) z.Write(raw);
                var zipped = zip.ToArray();
                if (zipped.Length < raw.Length) disk = zipped;
            }
            int length = (disk.Length + 24 + 511) / 512 * 512;
            byte[] block = new byte[length]; disk.CopyTo(block, 0);
            int trailer = length - 24;
            entry.BREF.ib = (ulong)output.Position; entry.cb = (ushort)disk.Length;
            LittleEndianWriter.WriteUInt16(block, trailer, (ushort)disk.Length);
            LittleEndianWriter.WriteUInt16(block, trailer + 2, BlockTrailer.ComputeSignature(entry.BREF.ib, entry.BREF.bid.Value));
            LittleEndianWriter.WriteUInt32(block, trailer + 4, PSTCRCCalculation.ComputeCRC(disk, disk.Length));
            LittleEndianWriter.WriteUInt64(block, trailer + 8, entry.BREF.bid.Value);
            LittleEndianWriter.WriteUInt16(block, trailer + 16, 2);
            LittleEndianWriter.WriteUInt16(block, trailer + 18, (ushort)raw.Length);
            output.Write(block);
        }
        ulong pageId = 0x100000;
        BlockRef Page(List<byte[]> entries, int width, byte type, int level)
        {
            long position = (output.Position + 4095) / 4096 * 4096; output.Position = position;
            byte[] bytes = new byte[4096];
            for (int i = 0; i < entries.Count; i++) entries[i].CopyTo(bytes, i * width);
            LittleEndianWriter.WriteUInt16(bytes, 4056, (ushort)entries.Count);
            LittleEndianWriter.WriteUInt16(bytes, 4058, (ushort)(4056 / width));
            bytes[4060] = (byte)width; bytes[4061] = (byte)level;
            var reference = new BlockRef { bid = new BlockID(pageId++), ib = (ulong)position };
            bytes[4072] = bytes[4073] = type;
            LittleEndianWriter.WriteUInt16(bytes, 4074, BlockTrailer.ComputeSignature(reference.ib, reference.bid.Value));
            LittleEndianWriter.WriteUInt32(bytes, 4076, PSTCRCCalculation.ComputeCRC(bytes, 4072));
            LittleEndianWriter.WriteUInt64(bytes, 4080, reference.bid.Value);
            output.Write(bytes); return reference;
        }
        BlockRef Tree(List<byte[]> entries, int width, byte type)
        {
            int level = 0;
            while (entries.Count > 4056 / width)
            {
                var next = new List<byte[]>();
                foreach (var group in entries.Chunk(4056 / width))
                {
                    var reference = Page(group.ToList(), width, type, level);
                    var e = new byte[24]; Array.Copy(group[0], e, 8); reference.WriteBytes(e, 8); next.Add(e);
                }
                entries = next; width = 24; level++;
            }
            return Page(entries, width, type, level);
        }
        var nbytes = nodes.Select(n => { var b = new byte[32]; n.WriteBytes(b, 0); return b; }).ToList();
        // fork: 4K BBT entries put expanded size at +18 and reference count at +20.
        // The legacy writer puts cRef at +18, which makes other readers miss compression.
        var bbytes = blocks.OrderBy(b => b.BREF.bid.Value).Select(b =>
        {
            var bytes = new byte[24]; b.WriteBytes(bytes, 0);
            LittleEndianWriter.WriteUInt16(bytes, 18, expandedSizes[b.BREF.bid.Value]);
            LittleEndianWriter.WriteUInt16(bytes, 20, b.cRef);
            return bytes;
        }).ToList();
        var header = input.Header;
        header.root.BREFNBT = Tree(nbytes, 32, 0x81);
        header.root.BREFBBT = Tree(bbytes, 24, 0x80);
        header.wVer = 36; header.wMagicClient = "SO"; header.wVerClient = 12;
        header.root.ibFileEOF = (ulong)output.Length;
        header.root.ibAMapLast = 0x22000;
        output.Position = 0; output.Write(header.GetBytes(WriterCompatibilityMode.Outlook2003RTM));
    }
}
