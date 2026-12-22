/* Copyright (C) 2012-2016 ROM Knowledgeware. All rights reserved.
 * 
 * You can redistribute this program and/or modify it under the terms of
 * the GNU Lesser Public License as published by the Free Software Foundation,
 * either version 3 of the License, or (at your option) any later version.
 * 
 * Modified 2026-12-22 in ptsystems/pstfileformat-ng: fork: remember where the search for free space can start.
 * Maintainer: Tal Aloni <tal@kmrom.com>
 * 
 * Modified 2026 in pstfileformat-ng (changes marked "fork:", see FORK-CHANGES.md).
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PSTFileFormat
{
    public class AllocationHelper
    {
        public const int MaxAllocationLength = 8192;

        /// <summary>
        /// Caller must call ValidateAllocationMap() when done
        /// </summary>
        public static long AllocateSpaceForPage(PSTFile file)
        {
            return AllocateSpace(file, Page.Length, true);
        }

        /// <summary>
        /// Caller must call ValidateAllocationMap() when done
        /// </summary>
        public static long AllocateSpaceForBlock(PSTFile file, int allocationLength)
        {
            return AllocateSpace(file, allocationLength, false);
        }

        /// <returns>Offset of space allocated</returns>
        private static long AllocateSpace(PSTFile file, int allocationLength, bool pageAligned)
        {
            if (allocationLength > MaxAllocationLength)
            {
                throw new Exception("Invalid allocation length requested");
            }

            int numberOfPages = file.Header.root.NumberOfAllocationMapPages;

            AllocationMapPage targetPage = null;
            int targetPageIndex = 0;

            // fork: in-memory index (largest free run per AMap page, -1 = unknown). Without it every
            // allocation re-reads all AMap pages from the start of the file - quadratic for large files.
            List<int> maxFree = file.AMapMaxFree;
            List<bool> alignedFail = file.AMapAlignedFail;
            while (maxFree.Count < numberOfPages) { maxFree.Add(-1); alignedFail.Add(false); }

            // fork: every page before firstCandidate is known to have no room for this size
            int slot = GetCandidateSlot(allocationLength, pageAligned);
            int firstCandidate = file.AMapFirstCandidate[slot];
            for(int index = firstCandidate; index < numberOfPages; index++)
            {
                if (maxFree[index] >= 0 && maxFree[index] < allocationLength) continue;
                if (pageAligned && alignedFail[index]) continue;
                AllocationMapPage page = AllocationMapPage.ReadAllocationMapPage(file, index);
                int startOffset = page.FindContiguousSpace(allocationLength, pageAligned);
                if (startOffset > 0) // 0 is allocated to the AMAP itself and is not a valid value
                {
                    targetPage = page;
                    targetPageIndex = index;
                    break;
                }
                maxFree[index] = page.GetMaxContiguousSpace();
                if (pageAligned) alignedFail[index] = true;
            }

            if (targetPage == null)
            {
                // no space was found within existing pages
                targetPageIndex = numberOfPages;
                targetPage = GrowPST(file, targetPageIndex);
            }
            file.AMapFirstCandidate[slot] = targetPageIndex;

            int targetPageStartOffset = targetPage.FindContiguousSpace(allocationLength, pageAligned);
            targetPage.AllocateSpace(targetPageStartOffset, allocationLength);
            targetPage.WriteAllocationMapPage(file, targetPageIndex);
            while (maxFree.Count <= targetPageIndex) { maxFree.Add(-1); alignedFail.Add(false); }
            maxFree[targetPageIndex] = targetPage.GetMaxContiguousSpace();   // fork

            UpdateFMap(file, targetPage, targetPageIndex);

            file.Header.root.cbAMapFree -= (uint)allocationLength;

            //InvalidatePMap(file);
            //InvalidateDList(file);
            return AllocationMapPage.FirstPageOffset + (long)targetPageIndex * AllocationMapPage.MapppedLength + targetPageStartOffset;
        }

        // fork: one slot per number of 64-byte units, and one for page-aligned allocations
        internal const int NumberOfCandidateSlots = MaxAllocationLength / 64 + 2;

        private static int GetCandidateSlot(int allocationLength, bool pageAligned)
        {
            return pageAligned ? NumberOfCandidateSlots - 1 : (allocationLength + 63) / 64;
        }

        private static void UpdateFMap(PSTFile file, AllocationMapPage targetPage, int targetPageIndex)
        {
            byte fMax = (byte)Math.Min(255, targetPage.GetMaxContiguousSpace() / 64);
            int fmapPageIndex = FreeMapPage.GetFreeMapPageIndex(targetPageIndex);
            int fmapPageEntryIndex = FreeMapPage.GetFreeMapEntryIndex(targetPageIndex);

            if (fmapPageIndex >= 0)
            {
                FreeMapPage fmap = FreeMapPage.ReadFreeMapPage(file, fmapPageIndex);
                fmap.rgbFMapBits[fmapPageEntryIndex] = fMax;
                fmap.WriteFreeMapPage(file, fmapPageIndex);
            }
            else
            {
                file.Header.rgbFM[fmapPageEntryIndex] = fMax;
            }
        }

        /*
        private static void InvalidatePMap(PSTFile file)
        {
            file.BaseStream.Seek(PMapPage.FirstPageOffset, SeekOrigin.Begin);
            PMapPage pmap = PMapPage.GetFilledPMapPage();
            byte[] buffer = pmap.GetBytes(PMapPage.FirstPageOffset);
            file.BaseStream.Write(buffer, 0, buffer.Length);
        }

        private static void InvalidateDList(PSTFile file)
        {
            file.BaseStream.Seek(DensityListPage.FirstPageOffset, SeekOrigin.Begin);
            byte[] buffer = new byte[Page.Length];
            file.BaseStream.Write(buffer, 0, buffer.Length);
        }*/

        private static AllocationMapPage GrowPST(PSTFile file, int newPageIndex)
        {
            // The PST file MUST grow at integer multiples of the number of bytes mapped by an AMap
            ulong oldLength = (ulong)file.BaseStream.Length;
            ulong newLength = oldLength + AllocationMapPage.MapppedLength;
            file.BaseStream.Seek(0, SeekOrigin.End);
            byte[] buffer = CreateAllocationMapSegment(oldLength, newPageIndex, out var amap, out int freeSpaceInAMap);
            file.BaseStream.Write(buffer, 0, buffer.Length);
            file.Header.root.ibFileEOF = newLength;
            file.Header.root.ibAMapLast = oldLength;
            file.Header.root.cbAMapFree += (ulong)freeSpaceInAMap;
            file.Header.WriteToStream(file.BaseStream, file.WriterCompatibilityMode);

            return amap;
        }

        // Kept separate so >2 GiB and >8 GiB boundaries can be verified without huge files.
        private static byte[] CreateAllocationMapSegment(ulong offset, int newPageIndex,
            out AllocationMapPage amap, out int freeSpaceInAMap)
        {
            amap = new AllocationMapPage();
            freeSpaceInAMap = AllocationMapPage.MapppedLength - 512;
            byte[] buffer = new byte[AllocationMapPage.MapppedLength];
            if (newPageIndex % 8 == 0)
            { 
                // We need to write a PMap for backward compatibility
                PMapPage pmap = PMapPage.GetFilledPMapPage();
                ulong pmapOffset = PMapPage.FirstPageOffset + (ulong)(newPageIndex / 8) * PMapPage.MapppedLength;
                Array.Copy(pmap.GetBytes(pmapOffset), 0, buffer, 512, Page.Length);

                // Allocate the PMap out of the AMap
                amap.AllocateSpace(512, 512);
                freeSpaceInAMap -= 512;

                if (newPageIndex >= 128 && FreeMapPage.GetFreeMapEntryIndex(newPageIndex) == 0)
                {
                    // We need to write an FMap for backward compatibility
                    FreeMapPage fmap = new FreeMapPage();
                    fmap.rgbFMapBits[0] = 255;
                    int fmapPageIndex = FreeMapPage.GetFreeMapPageIndex(newPageIndex);
                    ulong fmapOffset = FreeMapPage.FirstPageOffset + (ulong)fmapPageIndex * FreeMapPage.MapppedLength;
                    Array.Copy(fmap.GetBytes(fmapOffset), 0, buffer, 1024, Page.Length);

                    // Allocate the FMap out of the AMap
                    amap.AllocateSpace(1024, 512);
                    freeSpaceInAMap -= 512;
                }

                // fork: FPMap boundaries do not coincide with FMap boundaries; both follow a PMap.
                if (newPageIndex >= (128 * 64) && FPMapPage.GetFPMapEntryIndex(newPageIndex) == 0)
                {
                    // We need to write a FPMap for backward compatibility
                    FPMapPage fpmap = new FPMapPage();
                    int fpmapPageIndex = FPMapPage.GetFPMapPageIndex(newPageIndex);
                    ulong fpmapOffset = FPMapPage.FirstPageOffset + (ulong)fpmapPageIndex * FPMapPage.MapppedLength;
                    Array.Copy(fpmap.GetBytes(fpmapOffset), 0, buffer, 1024, Page.Length);

                    // Allocate the FPMap out of the AMap
                    amap.AllocateSpace(1024, 512);
                    freeSpaceInAMap -= 512;
                }
            }
            Array.Copy(amap.GetBytes(offset), 0, buffer, 0, AllocationMapPage.Length);
            return buffer;
        }

        public static void FreePageAllocation(PSTFile file, long offset)
        {
            FreeAllocation(file, offset, Page.Length);
        }

        /// <param name="offset">Within the PST file</param>
        public static void FreeAllocation(PSTFile file, long offset, int allocationLength)
        {
            int numberOfPages = file.Header.root.NumberOfAllocationMapPages;
            
            if (offset < AllocationMapPage.FirstPageOffset)    
            {
                throw new ArgumentException("Allocation offset to free cannot be before the first AMAP");
            }

            int pageIndex = (int)((offset - AllocationMapPage.FirstPageOffset) / AllocationMapPage.MapppedLength);
            if (pageIndex >= numberOfPages)
            {
                throw new ArgumentException("Allocation offset to free cannot be after the area mapped by the last AMAP");
            }

            AllocationMapPage page = AllocationMapPage.ReadAllocationMapPage(file, pageIndex);
            int pageStartOffset = (int)((offset - AllocationMapPage.FirstPageOffset) % AllocationMapPage.MapppedLength);
            if (pageStartOffset < AllocationMapPage.Length)
            {
                throw new ArgumentException("Allocation offset to free cannot be within the AMAP page");
            }
            page.FreeAllocatedSpace(pageStartOffset, allocationLength);

            page.WriteAllocationMapPage(file, pageIndex);
            if (pageIndex < file.AMapMaxFree.Count)   // fork: invalidate index entry
            {
                file.AMapMaxFree[pageIndex] = -1;
                file.AMapAlignedFail[pageIndex] = false;
            }
            for (int slot = 0; slot < NumberOfCandidateSlots; slot++)   // fork: the page has room again
            {
                file.AMapFirstCandidate[slot] = Math.Min(file.AMapFirstCandidate[slot], pageIndex);
            }
            UpdateFMap(file, page, pageIndex);

            file.Header.root.cbAMapFree += (uint)allocationLength;
        }

        public static void InvalidateAllocationMap(PSTFile file)
        {
            file.Header.root.IsAllocationMapValid = false;
            file.Header.WriteToStream(file.BaseStream, file.WriterCompatibilityMode);
        }

        public static void ValidateAllocationMap(PSTFile file)
        {
            file.Header.root.IsAllocationMapValid = true;
            file.Header.WriteToStream(file.BaseStream, file.WriterCompatibilityMode);
        }
    }
}
