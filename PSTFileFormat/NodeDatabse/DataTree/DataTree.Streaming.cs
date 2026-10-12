// SPDX-License-Identifier: LGPL-3.0-or-later
// Modified 2026 in pstfileformat-ng: fork: bounded-memory data transfer.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace PSTFileFormat
{
    public partial class DataTree
    {
        // Reads payload blocks without retaining them in BufferedBlockStore's cache.
        public Stream OpenRead() => new BlockReadStream(ReadPayloadBlocks().GetEnumerator(), TotalDataLength);

        IEnumerable<byte[]> ReadPayloadBlocks()
        {
            if (m_rootBlock == null) yield break;
            if (m_rootBlock is DataBlock single) { yield return single.Data; yield break; }
            IEnumerable<BlockID> Leaves(XBlock x) => x.rgbid;
            var groups = m_rootBlock is XBlock direct ? new[] { direct } : ReadGroups((XXBlock)m_rootBlock);
            foreach (var group in groups)
                foreach (var id in Leaves(group))
                    yield return (GetBlockWithoutCaching(id) as DataBlock ?? throw new InvalidDataException("Expected payload block.")).Data;
        }

        IEnumerable<XBlock> ReadGroups(XXBlock root)
        {
            foreach (var id in root.rgbid)
                yield return GetBlockWithoutCaching(id) as XBlock ?? throw new InvalidDataException("Expected XBLOCK.");
        }

        // Produces a new, saved tree. Only one payload block and small BID lists are retained.
        // The enclosing store transaction must be aborted if input/cancellation fails.
        public static DataTree FromStream(PSTFile file, Stream input, int length, CancellationToken token = default)
        {
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            Block Persist(Block block)
            {
                token.ThrowIfCancellationRequested();
                block.BlockID = file.Header.AllocateNextBlockID();
                block.BlockID.Internal = block is not DataBlock;
                long offset = AllocationHelper.AllocateSpaceForBlock(file, block.TotalLength);
                block.WriteToStream(file.BaseStream, offset);
                file.BlockBTree.InsertBlockEntry(block.BlockID, offset, block.DataLength);
                return block;
            }
            var groups = new List<BlockID>();
            var leafIds = new List<BlockID>();
            int remaining = length, groupLength = 0;
            Block single = null;
            void FlushGroup()
            {
                var x = new XBlock { lcbTotal = (uint)groupLength };
                x.rgbid.AddRange(leafIds);
                groups.Add(Persist(x).BlockID);
                leafIds.Clear(); groupLength = 0;
            }
            do
            {
                token.ThrowIfCancellationRequested();
                int count = Math.Min(remaining, DataBlock.MaximumDataLength);
                var bytes = new byte[count]; input.ReadExactly(bytes);
                var block = Persist(new DataBlock(file.Header.bCryptMethod) { Data = bytes });
                single = block; leafIds.Add(block.BlockID); groupLength += count; remaining -= count;
                if (leafIds.Count == XBlock.MaximumNumberOfDataBlocks && remaining > 0) FlushGroup();
            } while (remaining > 0);
            if (input.ReadByte() != -1) throw new InvalidDataException("Payload exceeds its declared length.");
            if (groups.Count == 0 && leafIds.Count == 1) return new DataTree(file, single);
            if (groups.Count == 0)
            {
                var x = new XBlock { lcbTotal = (uint)length }; x.rgbid.AddRange(leafIds);
                return new DataTree(file, Persist(x));
            }
            FlushGroup();
            var xx = new XXBlock { lcbTotal = (uint)length }; xx.rgbid.AddRange(groups);
            return new DataTree(file, Persist(xx));
        }

        sealed class BlockReadStream : Stream
        {
            readonly IEnumerator<byte[]> blocks;
            readonly long length;
            byte[] current = Array.Empty<byte>();
            int offset;
            long position;
            bool ended, disposed;
            public BlockReadStream(IEnumerator<byte[]> blocks, long length) { this.blocks = blocks; this.length = length; }
            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
            public override int Read(Span<byte> target)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (target.Length == 0) return 0;
                while (offset == current.Length)
                {
                    if (ended) return 0;
                    if (!blocks.MoveNext())
                    {
                        ended = true;
                        if (position != length) throw new InvalidDataException("Payload shorter than declared length.");
                        return 0;
                    }
                    current = blocks.Current; offset = 0;
                    if (current.Length > length - position) throw new InvalidDataException("Payload exceeds declared length.");
                }
                int n = Math.Min(target.Length, current.Length - offset);
                current.AsSpan(offset, n).CopyTo(target); offset += n; position += n; return n;
            }
            protected override void Dispose(bool disposing) { if (disposing) blocks.Dispose(); disposed = true; base.Dispose(disposing); }
            public override bool CanRead => !disposed;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => length;
            public override long Position { get => position; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
