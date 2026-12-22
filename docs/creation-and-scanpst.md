# Unicode PST creation and Outlook validation

`PSTFile.Create(path, displayName)` constructs a wVer 23 Unicode PST from structures.
It needs neither Outlook nor a template file. Existing targets are never overwritten.
Creation uses a temporary file in the destination directory and publishes it only after
committing the allocation maps, BBT and NBT. Close the returned handle with `CloseFile()`.
The minimal visible hierarchy contains Deleted Items; it is suitable as an export store,
not a fully configured default delivery store with Inbox/Calendar/etc.

## Sources and compatibility findings

The implementation starts from [MS-PST minimum requirements](https://learn.microsoft.com/en-us/openspecs/office_file_formats/ms-pst/2b64b768-7a65-40cc-862f-5109aa81c5c5),
[mandatory nodes](https://learn.microsoft.com/en-us/openspecs/office_file_formats/ms-pst/661f9921-54ff-4768-b98c-91954312af52)
and the referenced property/table schemas. Nodes and heaps are assembled by library code;
there is no embedded binary PST or serialized Outlook template.

Observations on classic Outlook 16.0.20430.20146, Windows 11 x64, 2026-10-12:

- All findings come from creating files with this library and checking them with Outlook
  and SCANPST. No Microsoft files are part of this repository; only observations and
  logs of synthetic test files are included.
- Row ID and row version must occupy offsets 0/4 and bitmap positions 0/1. A library-only
  round trip accepted other placements, but SCANPST rejected them.
- Outlook's current schemas require additional columns (including binary replication
  item IDs, 0x30130102, 0x682F001F and MessageCcMe in search contents).
- SCANPST expects receive/outgoing tables and additional replication templates at
  0x62B, 0x64C, 0x6B6, 0x6D7 and 0x6F8. Their empty schemas were determined by comparing
  a generated file with a repaired copy, not by embedding the repaired file.
- Empty search queues, an SAL entry, and a disabled search criterion complete the minimal
  spam search object. The SDO is optional; reading an absent SDO now means an empty domain.
- The history map at 0xC01 uses an HN with client signature 0x9C. Its user root holds a
  pointer to a standard BTH with 16-byte keys and 4-byte values. A freshly created empty
  map passes this version of SCANPST. This internal schema is an observed compatibility
  behavior, not a guarantee for all Outlook releases.
- SCANPST 16.0.20625.20232 reports "Contents Table ..., row doesn't match sub-object" for small
  messages written in `Outlook2003RTM` mode. The same messages written in `Outlook2007SP2` or
  `Outlook2010RTM` mode, which calculate the message size differently, pass without diagnostics.
  `PSTFile.Create` therefore returns the file in `Outlook2010RTM` mode.

## Reproduction and evidence

```sh
dotnet test tests/PSTFileFormat.Tests -c Release
```

The four tests cover fresh identities, mandatory table layout, no-clobber behavior,
invalid arguments and growth through multiple AMaps/NBT/BBT levels, including reopening
and further writes.

On Windows with classic Outlook, run `tools/Test-ScanPst.ps1` against a synthetic file.
It creates a disposable copy, uses documented `-silent -no repair -log replace` arguments,
checks the completed UTF-16LE log and verifies that the PST hash did not change.
[Microsoft's arguments](https://learn.microsoft.com/en-us/microsoft-365-apps/outlook/data-files/scanpst-exe-runs-multiple-passes).
The observed process exit code was **1 both for clean and erroneous scans**; it is not a
reliable standalone verdict. English completion/diagnostic markers are assumed by this helper.

Checked artifacts:

- `validation/empty-unicode.txt`: all phases complete, no `!!` or `??` diagnostics.
- `validation/synthetic-export.txt`: likewise, for a Unicode message with two recipients,
  a binary attachment and an embedded message with its own recipient.
- Outlook COM opened the generated PST, read the original subject/recipient/attachment
  counts, added a folder, moved a newly saved draft into it and retrieved that message by
  EntryID from the expected store. The independent library then read both messages back.
  Outlook initially saved drafts in the profile's default store; the test must explicitly
  check the parent store and move the item. A lingering laboratory Outlook process was
  stopped after successful save/readback and Quit to release its file lock.

This is evidence for one Outlook build and synthetic fixtures, not a broad production
compatibility claim. ANSI/4K-page creation, general corruption recovery and search indexing
are not implemented by this change.
