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
using System.IO;
using System.Text;
using Utilities;

namespace PSTFileFormat
{
    public abstract class Block
    {
        public const int MaximumLength = 8192;

        public BlockTrailer BlockTrailer;
        
        public Block()
        {
            BlockTrailer = new BlockTrailer();
        }

        public Block(byte[] buffer)
        {
            BlockTrailer = BlockTrailer.ReadFromEndOfBuffer(buffer);
        }

        public abstract void WriteDataBytes(byte[] buffer, ref int offset);

        public byte[] GetBytes(ulong fileOffset)
        {
            byte[] buffer = new byte[this.TotalLength];
            int paddingLength = this.TotalLength - this.DataLength - BlockTrailer.Length;
            BlockTrailer.cb = (ushort)this.DataLength;
            int offset = 0x00;
            WriteDataBytes(buffer, ref offset);
            offset += paddingLength;
            BlockTrailer.WriteBytes(buffer, this.DataLength, offset, fileOffset);
            return buffer;
        }

        public static int GetTotalBlockLength(int dataLength)
        {
            // block is padded to 64-byte alignment
            int lengthWithTrailer = dataLength + BlockTrailer.Length;
            int length = (int)Math.Ceiling((double)lengthWithTrailer / 64) * 64;
            return length;
        }

        // fork: validate the on-disk bytes before interpreting/decompressing them.
        public static Block ReadFromStream(Stream stream, BlockRef blockRef, int dataLength,
            bCryptMethodName bCryptMethod, bool unicode4K = false)
        {
            int trailerSize = unicode4K ? 24 : 16;
            int alignment = unicode4K ? 512 : 64;
            int maximum = unicode4K ? 65512 : 8176;
            if (dataLength < 0 || dataLength > maximum)
                throw new InvalidDataException("Invalid block length.");
            int totalLength = (dataLength + trailerSize + alignment - 1) / alignment * alignment;
            if (blockRef.ib > (ulong)stream.Length || (ulong)totalLength > (ulong)stream.Length - blockRef.ib)
                throw new EndOfStreamException("Block lies outside the file.");
            stream.Position = (long)blockRef.ib;
            byte[] disk = new byte[totalLength];
            stream.ReadExactly(disk);
            int trailerOffset = totalLength - trailerSize;
            var trailer = new BlockTrailer(disk, trailerOffset);
            if (blockRef.bid.LookupValue != trailer.bid.LookupValue) throw new InvalidBlockIDException();
            if (dataLength != trailer.cb) throw new InvalidDataException("Block length disagrees with BBT.");
            if (PSTCRCCalculation.ComputeCRC(disk, dataLength) != trailer.dwCRC) throw new InvalidChecksumException();
            if (trailer.wSig != BlockTrailer.ComputeSignature(blockRef.ib, blockRef.bid.Value)) throw new InvalidChecksumException();

            byte[] data = disk.AsSpan(0, dataLength).ToArray();
            int uncompressed = unicode4K ? LittleEndianConverter.ToUInt16(disk, trailerOffset + 18) : dataLength;
            if (uncompressed != 0 && uncompressed != dataLength)
            {
                if (uncompressed > maximum) throw new InvalidDataException("Decompressed block exceeds the format limit.");
                if (bCryptMethod != bCryptMethodName.NDB_CRYPT_NONE)
                    throw new NotSupportedException("Compressed and encrypted OST blocks are not supported together.");
                using var input = new MemoryStream(data, false);
                using var inflater = new System.IO.Compression.ZLibStream(input, System.IO.Compression.CompressionMode.Decompress);
                data = new byte[uncompressed];
                inflater.ReadExactly(data);
                if (inflater.ReadByte() != -1) throw new InvalidDataException("Decompressed block exceeds its declared size.");
            }
            // Existing block parsers consume a 16-byte trailer; normalize only the in-memory representation.
            byte[] buffer = new byte[data.Length + 16];
            data.CopyTo(buffer, 0);
            trailer.cb = checked((ushort)data.Length);
            trailer.WriteBytes(buffer, data.Length, data.Length, blockRef.ib);
            if (!trailer.bid.Internal) return new DataBlock(buffer, bCryptMethod);
            if (data.Length < 8) throw new InvalidDataException("Internal block header is truncated.");
            int count = LittleEndianConverter.ToUInt16(data, 2);
            int entrySize = data[0] == 1 ? 8 : data[1] == 0 ? 24 : 16;
            if (8 + count * entrySize > data.Length) throw new InvalidDataException("Internal block entry count exceeds its size.");
            if (data[0] == 1 && data[1] == 1) return new XBlock(buffer);
            if (data[0] == 1 && data[1] == 2) return new XXBlock(buffer);
            if (data[0] == 2 && data[1] == 0) return new SubnodeLeafBlock(buffer);
            if (data[0] == 2 && data[1] == 1) return new SubnodeIntermediateBlock(buffer);
            throw new InvalidDataException("Unknown internal block type/level.");
        }

        /// <summary>
        /// Block signature (wSig) will be set before writing
        /// </summary>
        public void WriteToStream(Stream stream, long offset)
        {
            byte[] blockBytes = GetBytes((ulong)offset);
            stream.Seek(offset, SeekOrigin.Begin);
            stream.Write(blockBytes, 0, blockBytes.Length);
        }

        public abstract Block Clone();

        public BlockID BlockID
        {
            get
            {
                return this.BlockTrailer.bid;
            }
            set
            {
                this.BlockTrailer.bid = value;
            }
        }

        // Raw data contained in the block (excluding trailer and alignment padding)
        public abstract int DataLength
        {
            get;
        }

        public int TotalLength
        {
            get
            {
                return GetTotalBlockLength(this.DataLength);
            }
        }
    }
}
