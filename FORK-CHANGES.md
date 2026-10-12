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

Validation and research notes: [docs/creation-and-scanpst.md](docs/creation-and-scanpst.md).

Known upstream limitations that are **not** fixed yet:

- No 4K-page PST (wVer 36/37, Outlook 2013+ "large" format) support.
- Search indexing is not implemented. Windows Search service inspection exists as a helper; automatic detection is disabled in the current constructor.
