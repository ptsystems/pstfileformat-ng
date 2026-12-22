// SPDX-License-Identifier: LGPL-3.0-or-later
// Modified 2026-12-22 in ptsystems/pstfileformat-ng: fork: Create() uses the Outlook 2010 writer mode, new overload to choose it.
// fork: construct Unicode PST structures from MS-PST; no embedded PST template.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PSTFileFormat
{
    public partial class PSTFile
    {
        /// <summary>Create a Unicode (wVer 23) PST without Outlook or a template.
        /// The destination must not exist. Close the returned file with CloseFile().
        /// The file is returned in Outlook 2010 mode.</summary>
        public static PSTFile Create(string path, string displayName = "Personal Folders")
            => Create(path, displayName, WriterCompatibilityMode.Outlook2010RTM);

        /// <param name="writerCompatibilityMode">Mode of the returned file. Current SCANPST versions report
        /// small messages written in the Outlook 2003 modes as "row doesn't match sub-object".</param>
        public static PSTFile Create(string path, string displayName, WriterCompatibilityMode writerCompatibilityMode)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A path is required.", nameof(path));
            if (displayName == null) throw new ArgumentNullException(nameof(displayName));
            string target = Path.GetFullPath(path);
            if (System.IO.File.Exists(target)) throw new IOException("Target file already exists: " + target);
            string temporary = target + "." + Guid.NewGuid().ToString("N") + ".creating";
            PSTFile file = null;
            bool ownsTemporary = false;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    ownsTemporary = true;
                    WriteEmptyDatabase(stream);
                }
                file = new PSTFile(temporary);
                file.BeginSavingChanges();
                file.CreateStoreObjects(displayName);
                file.EndSavingChanges();
                file.m_stream.Flush(true);
                file.CloseFile();
                file = null;
                System.IO.File.Move(temporary, target); // never overwrite a competing creator
                return new PSTFile(target, FileAccess.ReadWrite, writerCompatibilityMode);
            }
            finally
            {
                file?.CloseFile();
                if (ownsTemporary && System.IO.File.Exists(temporary)) System.IO.File.Delete(temporary);
            }
        }

        private static void WriteEmptyDatabase(Stream stream)
        {
            var header = new PSTHeader();
            stream.SetLength((long)header.root.ibFileEOF);
            var amap = new AllocationMapPage();
            amap.AllocateSpace(512, 1536); // PMap and initial NBT/BBT pages
            amap.WriteToStream(stream, AllocationMapPage.FirstPageOffset);
            PMapPage.GetFilledPMapPage().WriteToStream(stream, PMapPage.FirstPageOffset);
            var nbt = new NodeBTreeLeafPage { cbEnt = 32, cEntMax = 15, Offset = 0x4800,
                BlockID = header.AllocateNextPageBlockID() };
            nbt.pageTrailer.ptype = PageTypeName.ptypeNBT;
            nbt.WriteToStream(stream, (long)nbt.Offset);
            var bbt = new BlockBTreeLeafPage { cbEnt = 24, cEntMax = 20, Offset = 0x4A00,
                BlockID = header.AllocateNextPageBlockID() };
            bbt.pageTrailer.ptype = PageTypeName.ptypeBBT;
            bbt.WriteToStream(stream, (long)bbt.Offset);
            header.root.BREFNBT = new BlockRef { bid = nbt.BlockID, ib = nbt.Offset };
            header.root.BREFBBT = new BlockRef { bid = bbt.BlockID, ib = bbt.Offset };
            header.WriteToStream(stream, WriterCompatibilityMode.Outlook2003RTM);
        }

        private void CreateStoreObjects(string displayName)
        {
            CreateTable(0x60D, HierarchyColumns);
            CreateTable(0x60E, ContentsColumns);
            CreateTable(0x60F, AssociatedColumns);
            CreateTable(0x610, SearchColumns);
            CreateTable(0x671, AttachmentColumns);
            CreateTable(0x692, RecipientColumns);
            foreach (uint nid in new uint[] { 0x1E1, 0xEC1, 0x2226 })
                NodeBTree.InsertNodeEntry(new NodeID(nid), null, null, new NodeID(0));

            // Additional Outlook 16 structures observed through SCANPST on synthetic files.
            CreateTable(0x62B, new uint[] { 0x001A001F, 0x66050003, 0x67F20003, 0x67F30003 });
            var receive = GetNode(0x62B).TableContext;
            int receiveRow = receive.AddRow(1);
            receive.SetStringProperty(receiveRow, PropertyID.PidTagMessageClass, "");
            receive.SetInt32Property(receiveRow, (PropertyID)0x6605, 0x122);
            receive.SetInt32Property(receiveRow, PropertyID.PidTagLtpRowId, 1);
            receive.SetInt32Property(receiveRow, PropertyID.PidTagLtpRowVer, (int)Header.AllocateNextUniqueID());
            receive.SaveChanges(new NodeID(0x62B));
            CreateTable(0x64C, new uint[] { 0x00390040, 0x0E100003, 0x0E140003, 0x67F20003, 0x67F30003 });
            CreateTable(0x6B6, new uint[] { 0x0E330014, 0x0E370102, 0x0E380003, 0x67F20003, 0x67F30003 });
            CreateTable(0x6D7, new uint[] { 0x001A001F, 0x0E300102, 0x0E310102, 0x0E330014, 0x0E340102,
                0x0E380003, 0x0E3E0102, 0x67F20003, 0x67F30003 });
            CreateTable(0x6F8, new uint[] { 0x0E330014, 0x30070040, 0x67F20003, 0x67F30003 });
            var activity = new DataTree(this);
            activity.AppendData(new byte[] { 0x23, 0x22, 0, 0 }); // registered empty spam search
            activity.SaveChanges();
            NodeBTree.InsertNodeEntry(new NodeID(0x201), activity, null, new NodeID(0));
            var criteria = PropertyContext.CreateNewPropertyContext(this);
            criteria.SetInt32Property((PropertyID)0x660B, 0);
            InsertPropertyContext(0x2227, 0, criteria);
            CreateEmptyHistoryMap();

            var names = PropertyContext.CreateNewPropertyContext(this);
            names.SetInt32Property((PropertyID)0x0001, 251);
            foreach (ushort prop in new ushort[] { 2, 3, 4 }) names.SetBytesProperty((PropertyID)prop, Array.Empty<byte>());
            InsertPropertyContext(0x61, 0, names);

            CreateInitialFolder(0x122, 0x122, "", true);
            CreateInitialFolder(0x8022, 0x122, "Top of Personal Folders", true);
            CreateInitialFolder(0x8042, 0x122, "Search Root", false);
            CreateInitialFolder(0x8062, 0x8022, "Deleted Items", false);
            AddInitialHierarchyRow(0x122, 0x8022);
            AddInitialHierarchyRow(0x122, 0x8042);
            AddInitialHierarchyRow(0x8022, 0x8062);

            // The optional search implementation is empty. A minimal spam search PC is retained
            // as specified by MS-PST 2.7.1; it has no active criteria or search results.
            var spam = PropertyContext.CreateNewPropertyContext(this);
            spam.SetStringProperty(PropertyID.PidTagDisplayName, "SPAM Search Folder 2");
            spam.SetInt32Property(PropertyID.PidTagContentCount, 0);
            spam.SetInt32Property(PropertyID.PidTagContentUnreadCount, 0);
            spam.SetBooleanProperty(PropertyID.PidTagSubfolders, false);
            spam.SetInt32Property((PropertyID)0x3601, 2);
            InsertPropertyContext(0x2223, 0x122, spam);
            CreateTable(0x2230, SearchColumns);
            AddInitialHierarchyRow(0x122, 0x2223);

            var store = PropertyContext.CreateNewPropertyContext(this);
            byte[] uid = Guid.NewGuid().ToByteArray();
            store.SetBytesProperty((PropertyID)0x0FF9, uid);
            store.SetInt32Property((PropertyID)0x67FF, 0); // no PST password
            store.SetStringProperty(PropertyID.PidTagDisplayName, displayName);
            store.SetBytesProperty((PropertyID)0x35E0, CreateEntryId(uid, 0x8022));
            store.SetBytesProperty((PropertyID)0x35E3, CreateEntryId(uid, 0x8062));
            store.SetBytesProperty((PropertyID)0x35E7, CreateEntryId(uid, 0x8042));
            InsertPropertyContext(0x21, 0, store);
        }

        private void CreateEmptyHistoryMap()
        {
            // HMP observed in Outlook 16: heap client 0x9C, root is a HID pointing to
            // a standard BTH with 16-byte replication keys and 4-byte NID values.
            var heap = HeapOnNode.CreateNewHeap(this);
            var root = heap.AddItemToHeap(new byte[4]);
            var bth = new BTreeOnHeapHeader { cbKey = 16, cbEnt = 4 };
            var index = heap.AddItemToHeap(bth.GetBytes());
            byte[] pointer = new byte[4];
            Utilities.LittleEndianWriter.WriteUInt32(pointer, 0, index.Value);
            heap.ReplaceHeapItem(root, pointer);
            var header = heap.HeapHeader;
            header.bClientSig = (OnHeapTypeName)0x9C;
            header.hidUserRoot = root;
            heap.UpdateHeapHeader(header);
            heap.SaveChanges();
            NodeBTree.InsertNodeEntry(new NodeID(0xC01), heap.DataTree, null, new NodeID(0));
        }

        private static byte[] CreateEntryId(byte[] uid, uint nid)
        {
            byte[] entry = new byte[24];
            Array.Copy(uid, 0, entry, 4, 16);
            Utilities.LittleEndianWriter.WriteUInt32(entry, 20, nid);
            return entry;
        }

        private void InsertPropertyContext(uint nid, uint parent, PropertyContext pc)
        {
            pc.SaveChanges();
            NodeBTree.InsertNodeEntry(new NodeID(nid), pc.DataTree, pc.SubnodeBTree, new NodeID(parent));
        }

        private void CreateInitialFolder(uint nid, uint parent, string name, bool children)
        {
            var pc = PropertyContext.CreateNewPropertyContext(this);
            pc.SetStringProperty(PropertyID.PidTagDisplayName, name);
            pc.SetStringProperty(PropertyID.PidTagContainerClass, "IPF.Note");
            pc.SetInt32Property(PropertyID.PidTagContentCount, 0);
            pc.SetInt32Property(PropertyID.PidTagContentUnreadCount, 0);
            pc.SetInt32Property((PropertyID)0x3601, nid == 0x122 ? 0 : 1);
            pc.SetInt32Property((PropertyID)0x6635, 0);
            pc.SetInt32Property((PropertyID)0x6636, 0);
            pc.SetBooleanProperty(PropertyID.PidTagSubfolders, children);
            InsertPropertyContext(nid, parent, pc);
            CreateTable((nid & ~31u) | 13, HierarchyColumns);
            CreateTable((nid & ~31u) | 14, ContentsColumns);
            CreateTable((nid & ~31u) | 15, AssociatedColumns);
        }

        private void AddInitialHierarchyRow(uint parent, uint child)
        {
            var tableId = new NodeID((parent & ~31u) | 13);
            var table = GetNode(tableId).TableContext;
            int row = table.AddRow(child);
            TableContextHelper.CopyProperties(GetNode(child).PC, table, row);
            table.SetInt32Property(row, PropertyID.PidTagLtpRowId, (int)child);
            table.SetInt32Property(row, PropertyID.PidTagLtpRowVer, (int)Header.AllocateNextUniqueID());
            table.SaveChanges(tableId);
        }

        private void CreateTable(uint nid, uint[] tags)
        {
            // Row ID must be the first four bytes of each row; all 4/8-byte cells precede booleans.
            var ordered = tags.Distinct().OrderBy(t => t == 0x67F20003 ? 0 : t == 0x67F30003 ? 1 : (t & 0xFFFF) == 0x000B ? 3 : 2);
            var columns = new List<TableColumnDescriptor>();
            ushort offset = 0;
            foreach (uint tag in ordered)
            {
                ushort type = (ushort)tag;
                byte size = type == 0x000B ? (byte)1 : type == 0x0040 || type == 0x0014 ? (byte)8 : (byte)4;
                columns.Add(new TableColumnDescriptor { Tag = tag, cbData = size, ibData = offset, iBit = (byte)columns.Count });
                offset += size;
            }
            var table = TableContext.CreateNewTableContext(this, columns);
            table.SaveChanges();
            NodeBTree.InsertNodeEntry(new NodeID(nid), table.DataTree, table.SubnodeBTree, new NodeID(0));
        }

        // MS-PST 2.4.4.4.1, 2.4.4.5.1, 2.4.4.6.1, 2.4.8.6.2.1, 2.4.6.1.1, 2.4.5.3.1.
        // ContainerClass uses its canonical Unicode type (0x001F), as expected by Outlook and this library.
        private static readonly uint[] HierarchyColumns = { 0x0E300102, 0x0E330014, 0x0E340102, 0x0E380003,
            0x3001001F, 0x36020003, 0x36030003, 0x360A000B, 0x3613001F, 0x66350003, 0x66360003, 0x67F20003, 0x67F30003 };
        private static readonly uint[] ContentsColumns = { 0x00170003, 0x001A001F, 0x00360003, 0x0037001F,
            0x00390040, 0x0042001F, 0x0057000B, 0x0058000B, 0x0070001F, 0x00710102, 0x0E03001F, 0x0E04001F,
            0x0E060040, 0x0E070003, 0x0E080003, 0x0E170003, 0x0E300102, 0x0E330014, 0x0E340102, 0x0E380003,
            0x0E3C0102, 0x0E3D0102, 0x10970003, 0x30130102, 0x30080040, 0x65C60003, 0x67F20003, 0x67F30003 };
        private static readonly uint[] AssociatedColumns = { 0x001A001F, 0x0E070003, 0x0E170003, 0x3001001F,
            0x67F20003, 0x67F30003, 0x682F001F, 0x6800001F, 0x6803000B, 0x68051003, 0x70030003, 0x70040102,
            0x70050102, 0x7006001F, 0x70070003 };
        private static readonly uint[] SearchColumns = { 0x00170003, 0x001A001F, 0x00360003, 0x0037001F,
            0x0042001F, 0x0057000B, 0x0058000B, 0x0E03001F, 0x0E04001F, 0x0E05001F, 0x0E060040, 0x0E070003,
            0x0E080003, 0x0E170003, 0x0E2A000B, 0x30080040, 0x67F10003, 0x67F20003, 0x67F30003 };
        private static readonly uint[] AttachmentColumns = { 0x0E200003, 0x3704001F, 0x37050003, 0x370B0003, 0x67F20003, 0x67F30003 };
        private static readonly uint[] RecipientColumns = { 0x0C150003, 0x0E0F000B, 0x0FF90102, 0x0FFE0003,
            0x0FFF0102, 0x3001001F, 0x3002001F, 0x3003001F, 0x300B0102, 0x39000003, 0x39FF001F,
            0x3A40000B, 0x67F20003, 0x67F30003 };
    }
}
