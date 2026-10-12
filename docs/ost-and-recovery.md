# Unicode OST reading and recovery views

The library reads Unicode PST/OST version 23 and the version 36 layout with 4096-byte
index pages, 512-byte-aligned blocks, 24-byte block trailers and bounded zlib decompression.
Modern heap IDs use 14 item-index bits and a block index starting at bit 19.
XXBLOCK reading uses actual child fanout. Table rows use the format's block capacity.
The store's IPM subtree entry ID takes precedence over historical fixed folder NIDs.

```csharp
using var store = new PSTFile("mailbox.ost", FileAccess.Read);
foreach (var folder in store.TopOfPersonalFolders.GetChildFolders())
    Console.WriteLine(folder.DisplayName);
foreach (var node in store.EnumerateNodes())
    Console.WriteLine($"{node.nid.Value:X8} parent={node.nidParent.Value:X8}");
```

OST and version 36 are read-only: opening them for writing fails explicitly. `PSTFile`
now implements `IDisposable`; existing `CloseFile()` callers remain supported.
Unsupported formats and truncated headers throw descriptive exceptions instead of returning
an object with a null header. Failed constructors immediately release the file handle.

## Diagnostics and recovery

```csharp
using var store = PSTFile.OpenForRecovery("damaged.pst", scanDetachedPages: true);
store.ValidateBlocks();
// Version 23 only (512-byte maps); version 36 allocation maps are not covered:
if (store.Header.wVer == 23) store.ValidateAllocationMaps();
var report = store.RecoveryReport;
var candidates = store.EnumerateNodes();
```

This explicit recovery entry point opens the source read-only and can bypass a bad **header**
checksum, recording the mismatch. It does not disable page/block CRC, ID, signature,
length, entry-count or compression checks. A bad index branch does not prevent visiting
its siblings. Missing block references and unreadable blocks are reported with IDs/offsets.
Cancellation tokens are supported for index scans and block validation.

When explicitly enabled and an active index is damaged, scanning discovers CRC-valid detached
NBT/BBT leaf pages. Conflicting detached records are excluded and reported. Active records
have priority. Detached pages may represent deleted or stale data; this is candidate recovery,
not a guaranteed reconstruction of the last committed database. Without this option, only
reachable valid index branches contribute records.

The companion `pst-export` project's `analyze` and `recover` commands consume this view.
`recover` rebuilds folders, contents tables, allocation maps and indexes in a **new version 23
PST**, copying readable properties, recipients and attachments, including embedded messages.
It does not patch the original file or copy source-store identity/synchronization metadata.

## Validation

23 library tests cover creation regressions, legacy OST headers, compressed and uncompressed
4K stores with multiple index levels, 14-bit heap item IDs and second-block heap IDs,
indexed property contexts, damaged header/NBT/BBT recovery, unsupported/truncated input
and read-only/no-clobber behavior. The exporter supplies 18 additional tests including
full OST-to-PST conversion, damaged messages/content tables, partial attachment recovery,
source preservation and cancellation.

The 4K fixtures are generated from known synthetic PST structures; **they are not captured
Outlook OSTs**. Their helper deliberately accepts only single-block input heaps. It rebuilds
physical blocks/index pages and applies compression, rather than just changing the header.
Tests for larger heap addressing use explicit in-memory heap fixtures.

Independent libpff 20231205 identifies the generated file as a 64-bit 4K OST and exports the
same byte-for-byte content tree as the corresponding PST. It reports an embedded-message
attachment-descriptor diagnostic on **both** the PST baseline and the OST; therefore this
is a differential read check, not a clean libpff validation claim.

The exporter records SCANPST results for rebuilt PSTs in its `docs/validation` directory.
Real mailbox PST/OST samples are also covered by validation on the test VM. The exporter records
completed anonymous counts and content-comparison results in `docs/validation/real-mailbox-results.json`;
original files, message data and raw reports remain on the VM.

## Boundaries

- No ANSI versions 14/15, WIP version 37, OST writes or 4K creation.
- Simultaneous compression and encryption is explicitly unsupported. Standard uncompressed
  permute/cyclic data continues to use the existing decoders. Missing/invalid CRCs are rejected.
- OST caches may omit bodies/attachments that were never downloaded; missing bytes cannot be
  reconstructed from the file. This implementation cannot download them from Exchange.
- Analysis checks physical indexes/blocks and readable message content; it does not certify
  every allocation-map bit, reference count, search index or Outlook synchronization invariant.
- No raw unindexed-block carving, no repair of corrupt block payloads, and no automatic choice
  between conflicting detached records. If valid leaf pages are gone, their records may be lost.
- Recovery currently inventories the index in memory. Broader production-file and
  version coverage is still needed; this is experimental, not a SCANPST replacement.

## Sources

- [MS-PST HEADER](https://learn.microsoft.com/en-us/openspecs/office_file_formats/ms-pst/c9876f5a-664b-46a3-9887-ba63f113abf5)
- [libpff format specification](https://github.com/libyal/libpff/blob/main/documentation/Personal%20Folder%20File%20%28PFF%29%20format.asciidoc): 4K pages, blocks, local descriptors and heap references.
- [libpff block reader](https://github.com/libyal/libpff/blob/main/libpff/libpff_data_block.c): stored/uncompressed sizes and checksum ordering, checked against the specification. The C implementation is not included in this repository.

### Large-file allocation regression

A real OST rebuilt into a 6 GB PST exposed an inherited FPMap placement/indexing defect.
FPMaps are reserved after the PMap at AMap indexes 8192, 39936, ...; the first physical
FPMap is at 0x7C004800. Boundary tests check both intervals, on-disk page type/BID/CRC,
free-space reservation and conservative full bitmap values without allocating giant fixtures.
`ValidateAllocationMaps` checks version-23 AMap/PMap/FMap/FPMap trailers, required reserved
slots and the bitmap/header free-space total. This does not prove ownership of every allocated
slot, and does not validate the different version-36 allocation maps.

[MS-PST FPMap overview](https://learn.microsoft.com/en-us/openspecs/office_file_formats/ms-pst/e3948d31-8c7a-41a6-b08c-5edf1f7274a4)
and sections 2.2.2.7.1/2.2.2.7.6 of the specification describe the required page metadata and coverage.

### 4K block-index metadata correction (2026-10-13)

A read-only inspection of one BBT leaf from each real OST confirmed the layout:
stored length at entry +16, expanded length at +18, reference count at +20.
All 130 sampled entries matched the expanded length in their block trailer,
including 38 compressed blocks.

The fixture had reused the legacy entry writer, putting the reference count at +18.
It now writes the modern layout. The library also exposes `cbInflated` and reads the
modern reference count correctly; legacy entry parsing/writing remains unchanged.
Actual decompression already used the block trailer, explaining why our reader had
accepted the old fixture and the real files. No new strict index/trailer consistency
requirement has been added. A regression covers both layouts.

The deliberately minimal synthetic fixture is not a complete Outlook OST writer.
OST writing remains unsupported.

Validation of this correction: 23 library tests and 18 exporter tests pass. The
corrected compressed fixture converts to a fresh PST with 46 valid source blocks,
one recovered message, zero partial/skipped messages and no diagnostic findings.
This small fixture check supplements, and does not replace, the existing real-mailbox evidence.
