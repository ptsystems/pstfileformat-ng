// SPDX-License-Identifier: LGPL-3.0-or-later
// fork: read-only diagnostics and conservative index recovery.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Utilities;

namespace PSTFileFormat
{
    public sealed class StoreIssue
    {
        public string Code { get; set; }
        public string Detail { get; set; }
        public ulong? Offset { get; set; }
        public ulong? Id { get; set; }
    }

    public sealed class StoreRecoveryReport
    {
        public ushort FormatVersion { get; set; }
        public bool IsOST { get; set; }
        public bool ScannedDetachedPages { get; set; }
        public int IndexedNodes { get; set; }
        public int IndexedBlocks { get; set; }
        public int ValidBlocks { get; set; }
        public List<StoreIssue> Issues { get; } = new List<StoreIssue>();
        public void Add(string code, string detail, ulong? offset = null, ulong? id = null) =>
            Issues.Add(new StoreIssue { Code = code, Detail = detail, Offset = offset, Id = id });
    }

    public partial class PSTFile
    {
        private Dictionary<uint, NodeBTreeEntry> recoveryNodes;
        private Dictionary<ulong, BlockBTreeEntry> recoveryBlocks;
        public StoreRecoveryReport RecoveryReport { get; private set; }

        private PSTFile(string path, bool scanDetachedPages, CancellationToken cancellationToken)
        {
            m_stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                byte[] header = new byte[PSTHeader.HeaderLength];
                m_stream.ReadExactly(header);
                // Corrupt checksum fields may be bypassed ONLY in this explicit recovery entry point.
                // Magic, version, encryption and every recovered page/block remain validated.
                if (ByteReader.ReadAnsiString(header, 0, 4) != "!BDN" ||
                    !(header[8] == 'S' && (header[9] == 'M' || header[9] == 'O')) ||
                    !(BitConverter.ToUInt16(header, 10) == 23 || BitConverter.ToUInt16(header, 10) == 36))
                    throw new NotSupportedException("Recovery supports identifiable Unicode PST/OST versions 23 and 36 only.");
                m_header = new PSTHeader(header, false);
                if ((byte)m_header.bCryptMethod > 2) throw new NotSupportedException("Unsupported encryption method.");
                RecoveryReport = new StoreRecoveryReport { FormatVersion = m_header.wVer, IsOST = IsOST };
                try { _ = new PSTHeader(header); }
                catch (InvalidChecksumException) { RecoveryReport.Add("HEADER_CRC", "Header checksum mismatch; header fields are treated as untrusted hints."); }
                if (m_header.root.ibFileEOF != (ulong)m_stream.Length)
                    RecoveryReport.Add("FILE_LENGTH", $"Header EOF {m_header.root.ibFileEOF}, physical length {m_stream.Length}.");
                if (!m_header.root.IsAllocationMapValid)
                    RecoveryReport.Add("ALLOCATION_MAP", "Allocation map is marked invalid. Recovery does not use it to allocate or modify the source.");
                BuildRecoveryIndex(scanDetachedPages, cancellationToken);
            }
            catch { m_stream.Dispose(); throw; }
        }

        /// <summary>
        /// Opens an immutable recovery view. If an index branch is damaged, optionally discovers
        /// CRC-valid detached leaf pages. These can contain deleted/stale records; ambiguity is
        /// reported and conflicting detached records are excluded rather than guessed.
        /// </summary>
        public static PSTFile OpenForRecovery(string path, bool scanDetachedPages = false,
            CancellationToken cancellationToken = default) => new PSTFile(path, scanDetachedPages, cancellationToken);

        /// <summary>Enumerates the current NBT, independently of folder hierarchy/content tables.</summary>
        public IReadOnlyList<NodeBTreeEntry> EnumerateNodes()
        {
            if (recoveryNodes != null) return recoveryNodes.Values.OrderBy(n => n.nid.Value).ToList();
            var result = new List<NodeBTreeEntry>();
            var visited = new HashSet<ulong>();
            void Walk(BTreePage page)
            {
                if (!visited.Add(page.Offset)) throw new InvalidDataException("Repeated/cyclic NBT page.");
                if (page is NodeBTreeLeafPage leaf) result.AddRange(leaf.NodeEntryList);
                else if (page is BTreeIndexPage index)
                    foreach (var entry in index.IndexEntryList)
                    {
                        var child = BTreePage.ReadFromStream(BaseStream, entry.BREF, PageSize);
                        if (child.cLevel + 1 != page.cLevel || child.pageTrailer.ptype != PageTypeName.ptypeNBT)
                            throw new InvalidDataException("Invalid NBT child type/level.");
                        Walk(child);
                    }
                else throw new InvalidDataException("Expected NBT page.");
            }
            Walk(NodeBTree.RootPage);
            return result;
        }

        /// <summary>Validates all indexed block checksums, bounds and compression. Does not certify MAPI semantics.</summary>
        public void ValidateBlocks(CancellationToken cancellationToken = default)
        {
            if (RecoveryReport == null) throw new InvalidOperationException("Open with OpenForRecovery first.");
            RecoveryReport.Issues.RemoveAll(i => i.Code == "BLOCK_UNREADABLE" || i.Code == "NODE_REFERENCE");
            RecoveryReport.ValidBlocks = 0;
            foreach (var node in recoveryNodes.Values)
                foreach (var bid in new[] { node.bidData, node.bidSub })
                    if (bid.Value != 0 && !recoveryBlocks.ContainsKey(bid.LookupValue))
                        RecoveryReport.Add("NODE_REFERENCE", $"Node references missing block 0x{bid.Value:X}.", id: node.nid.Value);
            foreach (var entry in recoveryBlocks.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try { FindBlockByBlockID(entry.BREF.bid); RecoveryReport.ValidBlocks++; }
                catch (Exception ex) when (IsDataError(ex))
                { RecoveryReport.Add("BLOCK_UNREADABLE", ex.Message, entry.BREF.ib, entry.BREF.bid.Value); }
            }
        }

        /// <summary>Checks Unicode-23 allocation-map pages, reserved slots and the free-space total.
        /// Does not establish that every allocated slot has a live owner. Not a 4K OST map validator.</summary>
        public void ValidateAllocationMaps(CancellationToken cancellationToken = default)
        {
            if (RecoveryReport == null) throw new InvalidOperationException("Open with OpenForRecovery first.");
            if (Header.wVer != 23) throw new NotSupportedException("Allocation-map validation supports Unicode version 23 only.");
            RecoveryReport.Issues.RemoveAll(i => i.Code == "MAP_PAGE" || i.Code == "MAP_RESERVATION" || i.Code == "MAP_FREE");
            byte[] ReadMap(long offset, PageTypeName type)
            {
                try
                {
                    if (offset < 0 || offset > BaseStream.Length - 512) throw new InvalidDataException("Map outside file.");
                    byte[] page = new byte[512];
                    BaseStream.Position = offset;
                    BaseStream.ReadExactly(page);
                    if (page[496] != (byte)type || page[497] != (byte)type ||
                        BitConverter.ToUInt16(page, 498) != 0 || BitConverter.ToUInt64(page, 504) != (ulong)offset ||
                        BitConverter.ToUInt32(page, 500) != PSTCRCCalculation.ComputeCRC(page, 496))
                        throw new InvalidDataException("Invalid allocation-page type, checksum, signature or BID.");
                    return page;
                }
                catch (Exception ex) when (IsDataError(ex))
                { RecoveryReport.Add("MAP_PAGE", type + ": " + ex.Message, (ulong)offset); return null; }
            }
            ulong free = 0;
            bool allAMapsValid = true;
            for (long offset = AllocationMapPage.FirstPageOffset, index = 0; offset < BaseStream.Length;
                offset += AllocationMapPage.MapppedLength, index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var amap = ReadMap(offset, PageTypeName.ptypeAMap);
                if (amap == null) allAMapsValid = false;
                else
                    for (int i = 0; i < 496; i++)
                        for (int bit = 0; bit < 8; bit++)
                            if ((amap[i] & (1 << bit)) == 0) free += 64;
                void Reserved(int relative)
                {
                    if (amap != null && amap[relative / 512] != 255)
                        RecoveryReport.Add("MAP_RESERVATION", "Required map page is not fully allocated.", (ulong)(offset + relative));
                }
                Reserved(0);
                if (index % 8 == 0) { ReadMap(offset + 512, PageTypeName.ptypePMap); Reserved(512); }
                if (index >= 128 && (index - 128) % 496 == 0)
                { ReadMap(offset + 1024, PageTypeName.ptypeFMap); Reserved(1024); }
                if (index >= 8192 && (index - 8192) % 31744 == 0)
                { ReadMap(offset + 1024, PageTypeName.ptypeFPMap); Reserved(1024); }
            }
            if (allAMapsValid && free != Header.root.cbAMapFree)
                RecoveryReport.Add("MAP_FREE", $"Bitmap free bytes {free}, header free bytes {Header.root.cbAMapFree}.");
        }

        // Public for callers that perform best-effort per-item recovery; never swallow cancellation/OOM.
        public static bool IsDataError(Exception ex) => ex is IOException || ex is InvalidDataException || ex is ArgumentException ||
            ex is InvalidChecksumException || ex is InvalidBlockIDException || ex is NotSupportedException ||
            ex is IndexOutOfRangeException || ex is KeyNotFoundException || ex is FormatException || ex is OverflowException || ex is InvalidCastException ||
            ex.GetType() == typeof(Exception) ||
            ex.GetType().Namespace == typeof(PSTFile).Namespace;

        private void BuildRecoveryIndex(bool scanDetachedPages, CancellationToken token)
        {
            recoveryNodes = new Dictionary<uint, NodeBTreeEntry>();
            recoveryBlocks = new Dictionary<ulong, BlockBTreeEntry>();
            var activeNodes = new HashSet<uint>();
            var activeBlocks = new HashSet<ulong>();
            var ambiguousNodes = new HashSet<uint>();
            var ambiguousBlocks = new HashSet<ulong>();
            var visited = new HashSet<ulong>();
            bool damagedNBT = false, damagedBBT = false;
            void AddLeaf(BTreePage page, bool detached)
            {
                if (page is NodeBTreeLeafPage nodes)
                    foreach (var n in nodes.NodeEntryList)
                    {
                        uint id = n.nid.Value;
                        if (ambiguousNodes.Contains(id) || (detached && activeNodes.Contains(id))) continue;
                        if (recoveryNodes.TryGetValue(id, out var old) &&
                            (old.bidData.Value != n.bidData.Value || old.bidSub.Value != n.bidSub.Value || old.nidParent.Value != n.nidParent.Value))
                        {
                            recoveryNodes.Remove(id); ambiguousNodes.Add(id);
                            RecoveryReport.Add("AMBIGUOUS_NODE", "Conflicting NBT records excluded.", page.Offset, id);
                        }
                        else { recoveryNodes[id] = n; if (!detached) activeNodes.Add(id); }
                    }
                if (page is BlockBTreeLeafPage blocks)
                    foreach (var b in blocks.BlockEntryList)
                    {
                        ulong id = b.BREF.bid.LookupValue;
                        if (ambiguousBlocks.Contains(id) || (detached && activeBlocks.Contains(id))) continue;
                        if (recoveryBlocks.TryGetValue(id, out var old) && (old.BREF.ib != b.BREF.ib || old.cb != b.cb))
                        {
                            recoveryBlocks.Remove(id); ambiguousBlocks.Add(id);
                            RecoveryReport.Add("AMBIGUOUS_BLOCK", "Conflicting BBT records excluded.", page.Offset, id);
                        }
                        else { recoveryBlocks[id] = b; if (!detached) activeBlocks.Add(id); }
                    }
            }
            void Walk(BlockRef reference, PageTypeName type, int? expectedLevel = null)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!visited.Add(reference.ib)) throw new InvalidDataException("Repeated/cyclic index page.");
                    var page = BTreePage.ReadFromStream(m_stream, reference, PageSize);
                    if (page.pageTrailer.ptype != type || (expectedLevel.HasValue && page.cLevel != expectedLevel))
                        throw new InvalidDataException("Invalid index page type or child level.");
                    if (page is BTreeIndexPage index)
                        foreach (var e in index.IndexEntryList) Walk(e.BREF, type, page.cLevel - 1);
                    else AddLeaf(page, false);
                }
                catch (Exception ex) when (IsDataError(ex))
                {
                    if (type == PageTypeName.ptypeNBT) damagedNBT = true; else damagedBBT = true;
                    RecoveryReport.Add("INDEX_PAGE", ex.Message, reference.ib, reference.bid.Value);
                }
            }
            Walk(Header.root.BREFNBT, PageTypeName.ptypeNBT);
            Walk(Header.root.BREFBBT, PageTypeName.ptypeBBT);
            if (scanDetachedPages && (damagedNBT || damagedBBT))
            {
                RecoveryReport.ScannedDetachedPages = true;
                RecoveryReport.Add("DETACHED_SCAN", "Detached leaf pages may contain deleted/stale items. Recovered records are candidates, not a reconstruction of the last committed store.");
                byte[] bytes = new byte[PageSize];
                for (long offset = IsUnicode4K ? 0x22000 : 0x4400; offset <= m_stream.Length - PageSize; offset += PageSize)
                {
                    token.ThrowIfCancellationRequested();
                    if (visited.Contains((ulong)offset)) continue;
                    m_stream.Position = offset; m_stream.ReadExactly(bytes);
                    int t = IsUnicode4K ? 4072 : 496;
                    if (bytes[t] != bytes[t + 1] || bytes[IsUnicode4K ? 4061 : 491] != 0) continue;
                    if (!((damagedNBT && bytes[t] == 0x81) || (damagedBBT && bytes[t] == 0x80))) continue;
                    try
                    {
                        var reference = new BlockRef { bid = new BlockID(bytes, t + 8), ib = (ulong)offset };
                        AddLeaf(BTreePage.ReadFromStream(m_stream, reference, PageSize), true);
                    }
                    catch (Exception ex) when (IsDataError(ex)) { /* Non-pages and invalid candidates are not trusted. */ }
                }
            }
            RecoveryReport.IndexedNodes = recoveryNodes.Count;
            RecoveryReport.IndexedBlocks = recoveryBlocks.Count;
        }
    }
}
