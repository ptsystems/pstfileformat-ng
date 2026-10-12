// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Reflection;
using PSTFileFormat;

public sealed class AllocationBoundaryTests
{
    [Theory]
    [InlineData(8191, -1, 1023)]
    [InlineData(8192, 0, 0)]
    [InlineData(8199, 0, 0)]
    [InlineData(8200, 0, 1)]
    [InlineData(39935, 0, 3967)]
    [InlineData(39936, 1, 0)]
    public void FpMapIndexesAddressPmapBits(int amap, int page, int bit)
    {
        Assert.Equal(page, FPMapPage.GetFPMapPageIndex(amap));
        Assert.Equal(bit, FPMapPage.GetFPMapEntryIndex(amap));
    }

    [Theory]
    [InlineData(128, 0x82)]
    [InlineData(8192, 0x85)]
    [InlineData(39936, 0x85)]
    public void GrowthReservesAndChecksumsMapPagesAtTheirPhysicalOffsets(int index, byte type)
    {
        ulong offset = 0x4400UL + (ulong)index * 253952;
        object[] arguments = { offset, index, null, 0 };
        var method = typeof(AllocationHelper).GetMethod("CreateAllocationMapSegment", BindingFlags.NonPublic | BindingFlags.Static)!;
        var bytes = (byte[])method.Invoke(null, arguments)!;
        var amap = (AllocationMapPage)arguments[2];
        Assert.Equal(253952 - 1536, (int)arguments[3]);
        Assert.Equal(new byte[] { 255, 255, 255, 0 }, amap.rgbAMapBits.Take(4).ToArray());
        foreach (var (relative, expectedType) in new[] { (0, (byte)0x84), (512, (byte)0x83), (1024, type) })
        {
            var page = bytes.AsSpan(relative, 512).ToArray();
            Assert.Equal(expectedType, page[496]);
            Assert.Equal(expectedType, page[497]);
            Assert.Equal((ushort)0, BitConverter.ToUInt16(page, 498));
            Assert.Equal(offset + (ulong)relative, BitConverter.ToUInt64(page, 504));
            Assert.Equal(PSTCRCCalculation.ComputeCRC(page, 496), BitConverter.ToUInt32(page, 500));
        }
        Assert.Equal(1536, amap.FindContiguousSpace(512, true));
        if (type == 0x85) Assert.All(bytes.Skip(1024).Take(496), b => Assert.Equal(255, b));
    }
}
