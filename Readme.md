# pstfileformat-ng

> **This is a fork.** [ptsystems/pstfileformat-ng](https://github.com/ptsystems/pstfileformat-ng) is a
> modified version of [paro-it-de/pstfileformat-ng](https://github.com/paro-it-de/pstfileformat-ng) 1.4.0,
> which is itself a fork of [PSTFileFormat](https://github.com/ROM-Knowledgeware/PSTFileFormat) by
> ROM Knowledgeware (Tal Aloni). See [Changes in this fork](#changes-in-this-fork).
> The `ParoIT.PSTFileFormat` NuGet package is published by paro IT and does not contain these changes.

A C# library to read and write Outlook PST files, and to read Unicode OST files,
without Outlook or MAPI.

This is a maintained fork of [PSTFileFormat](https://github.com/ROM-Knowledgeware/PSTFileFormat)
1.3.1 by ROM Knowledgeware (Tal Aloni), which has not changed since 2019. It fixes
several bugs that corrupt data or make large files very slow, and adds creating new
PST files, reading OST files and a read-only recovery view.

## Package

```sh
dotnet add package ParoIT.PSTFileFormat
```

The namespaces and types are the same as in the original library (`PSTFileFormat`,
`PSTFile`, `PSTFolder`, ...), so existing code keeps working. Target framework is .NET 8.

## Changes in this fork

Compared to paro-it-de/pstfileformat-ng 1.4.0:

- Data trees with more than 1,021 blocks could end up referring to a freed block when they were
  changed after a save, which made the data unreadable.
- `DataTree.Clear()` removed only half of the blocks.
- Writing is much faster for folders with many messages, and faster for large files.
- `PSTFile.Create` returns the file in Outlook 2010 mode, because current SCANPST versions report
  small messages written in Outlook 2003 mode. A new overload takes the mode as a parameter.
- Recipients can be To, Cc or Bcc. Before, all of them were written as To.
- The default code page of new messages and appointments is UTF-8 instead of Hebrew (1255).
- A heap that is full now fails with an exception instead of storing a wrong reference.

[FORK-CHANGES.md](FORK-CHANGES.md) has the details.

## Changes in paro-it-de/pstfileformat-ng compared to PSTFileFormat 1.3.1

Fixes:

- 64-bit table cells (`PtypInteger64`, `PtypFloating64`, `PtypCurrency`, `PtypFloatingTime`)
  were allocated with 4 bytes, which corrupted table rows.
- Not all multi-valued properties were stored externally, although they are variable length.
- Every save stamped the current time as last modification time. Set
  `MessageObject.PreserveLastModificationTime` to keep the original value, for example when
  copying mail into an archive.
- Every allocation re-read all allocation map pages from the start of the file, so writing got
  slower with each message. 1,000 messages of 440 KB took 5:49 min; now about 6 s.
- Large files could place free page maps (FPMap) incorrectly.

New:

- String-named properties (`PidTagNameidStreamString`), e.g. categories
  (`PS_PUBLIC_STRINGS` "Keywords") and Internet headers. Only numeric names were supported.
- Create a new Unicode PST without Outlook or a template file.
- Read Unicode OST files, including 4K pages and compressed blocks (version 36 is experimental).
- `PSTFile.OpenForRecovery`: read-only view of damaged files with diagnostics.
- Streaming of large property values and attachments, and associated (FAI) messages.

Every modified file carries a modification notice, and each change is marked with a
`fork:` comment. [FORK-CHANGES.md](FORK-CHANGES.md) lists all of them.

## Examples

Create a new PST:

```csharp
var pst = PSTFile.Create("archive.pst", "Archive");
try
{
    pst.BeginSavingChanges();
    pst.TopOfPersonalFolders.CreateChildFolder("Export", FolderItemTypeName.Note);
    pst.EndSavingChanges();
}
finally { pst.CloseFile(); }
```

Existing files are never overwritten.

List all folders:

```csharp
void ListFolders(PSTFolder folder, string indent = "")
{
    Console.WriteLine(indent + folder.DisplayName + " (" + folder.ItemType + ")");
    foreach (PSTFolder child in folder.GetChildFolders())
        ListFolders(child, indent + "  ");
}

var file = new PSTFile("mailbox.ost", FileAccess.Read);
ListFolders(file.TopOfPersonalFolders);
file.CloseFile();
```

More in [creation and SCANPST validation](docs/creation-and-scanpst.md) and
[OST reading and recovery](docs/ost-and-recovery.md).

## Limits

- No ANSI PST files (versions 14/15), no WIP version 37.
- No writing of OST files and no creation of 4K files.
- No search indexing.
- OST caches may not contain bodies or attachments that were never downloaded.

## Behaviour you may notice when upgrading

- `PSTFile.Create` returns the file in Outlook 2010 mode. Opening an existing file with `new PSTFile(path)`
  still defaults to Outlook 2003 mode; pass a `WriterCompatibilityMode` to change that.
- New messages and appointments use code page 65001. Set `InternetCodepage` for anything else.
- The library targets .NET 8 instead of .NET Framework, and `Utilities` is part of the same
  assembly (`PSTFileFormat.dll`), so drop a separate reference to `Utilities.dll`.
- Saving still stamps the current time unless `PreserveLastModificationTime` is set, so
  existing code behaves as before.
- Malformed structures (repeated heap references, invalid heap or table dimensions) now fail
  with an exception instead of returning wrong data.

## Build and test

```sh
dotnet test tests/PSTFileFormat.Tests -c Release
```

The tests do not need Outlook. `tools/Test-ScanPst.ps1` additionally checks a file with
SCANPST on a Windows machine with classic Outlook.

## Contributing

Issues and pull requests are welcome. Please include a test, or a description of how the
file was created if it cannot be shared. Never attach PST or OST files that contain real mail.

## References

- [MS-PST: Outlook Personal Folders (.pst) File Format](https://learn.microsoft.com/en-us/openspecs/office_file_formats/ms-pst/141923d5-15ab-4ef1-a524-6dce75aae546)
- [MS-PST: How to navigate the node BTree](https://learn.microsoft.com/en-us/archive/blogs/openspecification/ms-pst-how-to-navigate-the-node-btree)
- [MS-PST: The relationship between nodes and blocks](https://learn.microsoft.com/en-us/archive/blogs/openspecification/ms-pst-the-relationship-between-nodes-and-blocks)

## License

GNU Lesser General Public License v3.0 or later, like the original
([COPYING.LESSER](COPYING.LESSER), [COPYING](COPYING)).

Copyright (C) 2012-2016 ROM Knowledgeware. Modifications Copyright (C) 2026 paro IT GmbH.
