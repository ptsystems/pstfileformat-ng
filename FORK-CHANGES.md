# pstfileformat-ng: changes against PSTFileFormat

Upstream: <https://github.com/ROM-Knowledgeware/PSTFileFormat>, version 1.3.1,
Copyright (C) 2012-2016 ROM Knowledgeware, licensed under the GNU Lesser General Public
License v3.0 or later (see `COPYING.LESSER` and `COPYING`).

This repository is a modified version. As required by LGPL-3.0 / GPL-3.0 section 5(a), every
modified file carries a notice in its header, and every change is marked with a `fork:` comment.
The fork as a whole remains under LGPL-3.0-or-later.

| # | Area | File(s) | Change | Why |
|---|------|---------|--------|-----|
| 1 | Build | `PSTFileFormat.csproj` | SDK-style project for .NET 8 (sources + `Utilities`) | modern toolchain, cross-platform build |
| 2 | Named properties | `Messaging/NamedProperties/PropertyNameToIDMap.cs` | `ObtainIDFromString()`: string-named properties (`PidTagNameidStreamString`, hash bucket via CRC32, MS-PST 2.4.7.5) | upstream only supports numeric (LID) names; Exchange uses string names, e.g. `PS_PUBLIC_STRINGS:"Keywords"` (categories) and `PS_INTERNET_HEADERS` |
| 3 | Tables | `ListsTablesAndProperties/Tables/TableContext.cs` | 8-byte cell width for `PtypInteger64`, `PtypFloating64`, `PtypCurrency`, `PtypFloatingTime` | upstream allocated 4 bytes, corrupting rows |
| 4 | Tables | `ListsTablesAndProperties/Tables/TableColumnDescriptor.cs` | all multi-valued types are stored externally (HNID) | multi-valued cells are variable-length; upstream only handled some of them |
| 5 | Messages | `Messaging/Messages/MessageObject.cs` | `PreserveLastModificationTime` | upstream stamps "now" on every save |
| 6 | Allocation | `NodeDatabse/AllocationHelper.cs`, `PSTFile.cs` | in-memory index of the largest free run per AMap page | upstream re-reads every AMap page from the start of the file on every allocation (quadratic). Measured: 1,000 messages x 440 KB took 5:49 min with per-100 time growing from 4.7 s to 70 s; with the index 6 s, flat at ~100 MB/s |
| 7 | Creation | `PSTFile.Create.cs`, `PSTHeader.cs`, `TableContext.cs` | Create new Unicode PSTs from structures, with required store/folder/table objects and observed Outlook 16 compatibility structures | remove the external template requirement |
| 8 | Search | `SearchDomainObject.cs` | treat an absent optional SDO as empty | permit writes to minimal stores and stores processed by SCANPST |
| 9 | Reading | Header, BTree/Page/Block, DataTree, HeapOnNode, TableContext | Read-only Unicode OST 23/36, 4K pages, compressed blocks, 14-bit heap IDs, actual XXBLOCK fanout; explicit unsupported-format errors and IDisposable | modern OST access |
| 10 | Recovery | `PSTFile.Recovery.cs`, reader bounds/checks | Read-only diagnostics, independent branch traversal, optional CRC-valid detached leaf discovery, ambiguity reporting and cancellation | recover readable content without modifying the source |
| 11 | Properties | `PropertyContext.cs`, `BTreeOnHeap.cs` | Enumerate indexed PC leaves; guard repeated heap references and invalid dimensions | preserve properties of larger messages and reject malformed structures |

Validation and research notes: [docs/creation-and-scanpst.md](docs/creation-and-scanpst.md).

Known upstream limitations that are **not** fixed yet:

- No ANSI, WIP (wVer 37), 4K writing, or OST writing. Version 36 reading is experimental; see [OST/recovery scope](docs/ost-and-recovery.md).
- Search indexing is not implemented. Windows Search service inspection exists as a helper; automatic detection is disabled in the current constructor.

2026-10-13: corrected Unicode 4K BBT expanded-size/reference-count decoding and the
synthetic fixture's BBT layout. Samples of real OST metadata confirm the distinction;
see `docs/ost-and-recovery.md`.

- Added sequential `DataTree.OpenRead` and exact-length `DataTree.FromStream` for blockwise payload transfer.
  The latter persists blocks immediately and requires aborting the enclosing transaction on failure.
- Property-context stream setters and length-only accounting avoid materializing large external values.
- Added associated-message creation and separate folder-table writes; ordinary content counts stay unchanged.
