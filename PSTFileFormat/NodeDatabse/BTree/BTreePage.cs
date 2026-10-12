/* Copyright (C) 2012-2016 ROM Knowledgeware. All rights reserved.
 * 
 * You can redistribute this program and/or modify it under the terms of
 * the GNU Lesser Public License as published by the Free Software Foundation,
 * either version 3 of the License, or (at your option) any later version.
 * 
 * Modified 2026 in pstfileformat-ng: fork: Unicode OST reading and recovery validation.
 *
 * Maintainer: Tal Aloni <tal@kmrom.com>
 */
using System;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.Linq;
using Utilities;

namespace PSTFileFormat
{
    public abstract class BTreePage : Page // BTPAGE
    {
        // private byte cEnt;    // The number of BTree entries stored in the page data.
        public ushort cEntMax;
        public byte cbEnt;   // The size of each BTree entry, in bytes. Implementations MUST use the size specified in cbEnt to advance to the next entry
        public byte cLevel;  // The depth level of this page. Leaf pages have a level of zero, whereas intermediate pages have a level greater than 0
        // public uint dwPadding
        
        public BTreeIndexPage ParentPage; // We use this to keep reference to the parent page
        public ulong Offset; // offset in PST file

        public BTreePage() : base()
        { 

        }

        public BTreePage(byte[] buffer) : base(buffer)
        {
            bool large = buffer.Length == 4096;
            int cEnt = large ? LittleEndianConverter.ToUInt16(buffer, 4056) : buffer[488];
            cEntMax = large ? LittleEndianConverter.ToUInt16(buffer, 4058) : buffer[489];
            cbEnt = buffer[large ? 4060 : 490];
            cLevel = buffer[large ? 4061 : 491];
            int minimum = cLevel > 0 || pageTrailer.ptype == PageTypeName.ptypeBBT ? 24 : 32;
            if (cbEnt < minimum || cEnt > cEntMax || cEntMax * cbEnt > (large ? 4056 : 488) || cLevel > 32)
                throw new InvalidDataException("Invalid B-tree entry count, width or level.");

            PopulateEntries(buffer, cEnt);
            var keys = this is BTreeIndexPage ix ? ix.IndexEntryList.Select(e => e.btkey).ToArray()
                : this is NodeBTreeLeafPage nb ? nb.NodeEntryList.Select(e => (ulong)e.nid.Value).ToArray()
                : ((BlockBTreeLeafPage)this).BlockEntryList.Select(e => e.BREF.bid.LookupValue).ToArray();
            if (cLevel > 0 && cEnt == 0) throw new InvalidDataException("Empty index branch.");
            for (int i = 1; i < keys.Length; i++)
                if (keys[i] <= keys[i - 1]) throw new InvalidDataException("Unsorted or duplicate B-tree keys.");
        }

        public abstract void PopulateEntries(byte[] buffer, int numberOfEntries);

        /// <returns>Number of entries</returns>
        public abstract int WriteEntries(byte[] buffer);

        public override byte[] GetBytes(ulong fileOffset)
        {
            byte[] buffer = new byte[Length];
            byte cEnt;
            
            cEnt = (byte)WriteEntries(buffer);
            buffer[488] = cEnt;
            buffer[489] = checked((byte)cEntMax);
            buffer[490] = cbEnt;
            buffer[491] = cLevel;
            pageTrailer.WriteToPage(buffer, fileOffset);

            return buffer;
        }

        public abstract ulong PageKey
        {
            get;
        }

        public static BTreePage ReadFromStream(Stream stream, BlockRef blockRef, int pageSize = 512)
        {
            long offset = (long)blockRef.ib;
            stream.Seek(offset, SeekOrigin.Begin);
            if (pageSize != 512 && pageSize != 4096) throw new ArgumentOutOfRangeException(nameof(pageSize));
            if (blockRef.ib > (ulong)stream.Length || stream.Length - offset < pageSize)
                throw new EndOfStreamException("B-tree page lies outside the file.");
            byte[] buffer = new byte[pageSize];
            stream.ReadExactly(buffer);
            int trailerOffset = pageSize == 4096 ? 4072 : 496;
            if (buffer[trailerOffset] != buffer[trailerOffset + 1])
                throw new InvalidDataException("B-tree page type copies disagree.");
            PageTypeName ptype = (PageTypeName)buffer[trailerOffset];
            BTreePage page;
            byte cLevel = buffer[pageSize == 4096 ? 4061 : 491];
            if (cLevel > 0)
            {
                // If cLevel is greater than 0, then each entry in the array is of type BTENTRY.
                page = new BTreeIndexPage(buffer);
            }
            else
            {
                // If cLevel is 0, then each entry is either of type BBTENTRY or NBTENTRY, depending on the ptype of the page.
                if (ptype == PageTypeName.ptypeBBT)
                {
                    page = new BlockBTreeLeafPage(buffer);
                }
                else if (ptype == PageTypeName.ptypeNBT)
                {
                    page = new NodeBTreeLeafPage(buffer);
                }
                else
                {
                    throw new ArgumentException("BTreePage has incorrect ptype");
                }
            }
            page.Offset = (ulong)blockRef.ib;
            if (blockRef.bid.Value != page.BlockID.Value)
            {
                throw new InvalidBlockIDException();
            }
            uint crc = PSTCRCCalculation.ComputeCRC(buffer, trailerOffset);
            if (page.pageTrailer.dwCRC != crc)
            {
                throw new InvalidChecksumException();
            }

            uint signature = BlockTrailer.ComputeSignature(blockRef.ib, blockRef.bid.Value);
            if (page.pageTrailer.wSig != signature)
            {
                throw new InvalidChecksumException();
            }
            return page;
        }
    }
}
