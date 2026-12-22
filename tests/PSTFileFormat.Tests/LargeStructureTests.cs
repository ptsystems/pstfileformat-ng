// SPDX-License-Identifier: LGPL-3.0-or-later
using PSTFileFormat;

public sealed class LargeStructureTests : IDisposable
{
    readonly string directory = Path.Combine(Path.GetTempPath(), "pst-large-" + Guid.NewGuid().ToString("N"));
    public LargeStructureTests() => Directory.CreateDirectory(directory);
    string PathFor(string name) => Path.Combine(directory, name);
    public void Dispose() => Directory.Delete(directory, true);

    static byte[] FullBlock(int seed)
    {
        var data = new byte[DataBlock.MaximumDataLength];
        new Random(seed).NextBytes(data);
        return data;
    }

    static DataTree CreateTree(PSTFile file, int blockCount)
    {
        var tree = new DataTree(file);
        tree.UpdateDataBlock(0, FullBlock(0));
        for (int i = 1; i < blockCount; i++) tree.AddDataBlock(FullBlock(i));
        return tree;
    }

    // Reads through a new tree, so only references that were really stored are followed.
    static void AssertStoredTree(PSTFile file, DataTree tree, int blockCount)
    {
        var stored = new DataTree(file, file.FindBlockByBlockID(tree.RootBlock.BlockID));
        Assert.Equal(blockCount, stored.DataBlockCount);
        Assert.Equal(blockCount * DataBlock.MaximumDataLength, stored.TotalDataLength);
        for (int i = 0; i < blockCount; i++) Assert.Equal(FullBlock(i), stored.GetDataBlock(i).Data);
    }

    [Fact]
    public void AppendingToSavedTwoLevelTreeUpdatesTheRootReference()
    {
        int count = XBlock.MaximumNumberOfDataBlocks + 2;
        using var file = PSTFile.Create(PathFor("append.pst"));
        file.BeginSavingChanges();
        var tree = CreateTree(file, count);
        tree.SaveChanges();
        tree.AddDataBlock(FullBlock(count));
        tree.SaveChanges();
        file.EndSavingChanges();
        AssertStoredTree(file, tree, count + 1);
    }

    [Fact]
    public void RemovingFromSavedTwoLevelTreeUpdatesTheRootReference()
    {
        int count = XBlock.MaximumNumberOfDataBlocks + 3;
        using var file = PSTFile.Create(PathFor("remove.pst"));
        file.BeginSavingChanges();
        var tree = CreateTree(file, count);
        tree.SaveChanges();
        tree.DeleteLastDataBlock();
        tree.SaveChanges();
        file.EndSavingChanges();
        AssertStoredTree(file, tree, count - 1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(XBlock.MaximumNumberOfDataBlocks + 2)]
    public void ClearRemovesEveryBlock(int count)
    {
        using var file = PSTFile.Create(PathFor("clear.pst"));
        file.BeginSavingChanges();
        var tree = CreateTree(file, count);
        tree.Clear();
        Assert.Equal(0, tree.DataBlockCount);
    }

    [Fact]
    public void FreedSpaceIsFoundAgain()
    {
        using var file = PSTFile.Create(PathFor("space.pst"));
        file.BeginSavingChanges();
        // Fill several allocation maps, then free one block in an early map.
        var offsets = Enumerable.Range(0, 200).Select(_ => AllocationHelper.AllocateSpaceForBlock(file, 8192)).ToList();
        Assert.Equal(offsets.Count, offsets.Distinct().Count());
        AllocationHelper.FreeAllocation(file, offsets[5], 8192);
        Assert.Equal(offsets[5], AllocationHelper.AllocateSpaceForBlock(file, 8192));
        AllocationHelper.FreeAllocation(file, offsets[7], 8192);
        Assert.InRange(AllocationHelper.AllocateSpaceForBlock(file, 4096), 0, offsets[7]);
    }

    [Fact]
    public void HeapReusesFreedSpaceInEarlierBlocks()
    {
        using var file = PSTFile.Create(PathFor("heap.pst"));
        file.BeginSavingChanges();
        var heap = HeapOnNode.CreateNewHeap(file);
        var ids = Enumerable.Range(0, 40).Select(i => heap.AddItemToHeap(Enumerable.Repeat((byte)i, 3000).ToArray())).ToList();
        Assert.True(ids[^1].hidBlockIndex > 10);
        heap.RemoveItemFromHeap(ids[3]);
        var reused = heap.AddItemToHeap(Enumerable.Repeat((byte)99, 3000).ToArray());
        Assert.Equal(ids[3].hidBlockIndex, reused.hidBlockIndex);
        for (int i = 0; i < ids.Count; i++)
            if (i != 3) Assert.All(heap.GetHeapItem(ids[i]), b => Assert.Equal((byte)i, b));
        Assert.All(heap.GetHeapItem(reused), b => Assert.Equal((byte)99, b));
    }
}
