// SPDX-License-Identifier: LGPL-3.0-or-later
using PSTFileFormat;

public sealed class CreateTests : IDisposable
{
    readonly string directory = Path.Combine(Path.GetTempPath(), "pst-create-" + Guid.NewGuid().ToString("N"));
    public CreateTests() => Directory.CreateDirectory(directory);
    string PathFor(string name) => Path.Combine(directory, name);
    public void Dispose() => Directory.Delete(directory, true);

    [Fact]
    public void AllocationValidationDetectsCorruptCompatibilityPages()
    {
        string path = PathFor("maps.pst");
        using (var created = PSTFile.Create(path)) { }
        using (var good = PSTFile.OpenForRecovery(path))
        {
            good.ValidateAllocationMaps();
            Assert.Empty(good.RecoveryReport.Issues);
        }
        byte[] bytes = File.ReadAllBytes(path);
        bytes[0x4600] ^= 1;
        File.WriteAllBytes(path, bytes);
        using var bad = PSTFile.OpenForRecovery(path);
        bad.ValidateAllocationMaps();
        Assert.Contains(bad.RecoveryReport.Issues, i => i.Code == "MAP_PAGE" && i.Offset == 0x4600);
    }

    [Fact]
    public void CreatesIndependentStoresWithPersistentIdentityAndRequiredTables()
    {
        byte[] first;
        var a = PSTFile.Create(PathFor("a.pst"), "Archiv – 日本");
        try
        {
            Assert.Equal(23, a.Header.wVer);
            Assert.True(a.Header.root.IsAllocationMapValid);
            Assert.Equal("Archiv – 日本", a.GetNode(0x21).PC.GetStringProperty(PropertyID.PidTagDisplayName));
            first = a.GetNode(0x21).PC.GetBytesProperty(PropertyID.PidTagRecordKey);
            Assert.Equal(16, first.Length);
            Assert.Equal(0, a.TopOfPersonalFolders.MessageCount);
            Assert.Single(a.TopOfPersonalFolders.GetChildFolders());
            foreach (uint nid in new uint[] { 0x60D, 0x60E, 0x60F, 0x610, 0x671, 0x692 })
            {
                var t = a.GetNode(nid).TableContext;
                Assert.Equal(0, t.RowCount);
                var id = t.Columns.Single(c => c.Tag == 0x67F20003);
                var version = t.Columns.Single(c => c.Tag == 0x67F30003);
                Assert.Equal(0, id.ibData);
                Assert.Equal(0, id.iBit);
                Assert.Equal(4, version.ibData);
                Assert.Equal(1, version.iBit);
            }
        }
        finally { a.CloseFile(); }
        var b = PSTFile.Create(PathFor("b.pst"));
        try { Assert.NotEqual(first, b.GetNode(0x21).PC.GetBytesProperty(PropertyID.PidTagRecordKey)); }
        finally { b.CloseFile(); }
        a = new PSTFile(PathFor("a.pst"), FileAccess.Read);
        try { Assert.Equal(first, a.GetNode(0x21).PC.GetBytesProperty(PropertyID.PidTagRecordKey)); }
        finally { a.CloseFile(); }
    }

    [Fact]
    public void ExistingDestinationIsNeverOverwritten()
    {
        string path = PathFor("existing.pst");
        byte[] original = { 1, 2, 3, 4 };
        File.WriteAllBytes(path, original);
        Assert.Throws<IOException>(() => PSTFile.Create(path));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(directory));
    }

    [Fact]
    public void InvalidArgumentsLeaveNoPartialFile()
    {
        Assert.Throws<ArgumentNullException>(() => PSTFile.Create(PathFor("bad.pst"), null));
        Assert.Throws<DirectoryNotFoundException>(() => PSTFile.Create(PathFor("missing/new.pst")));
        Assert.Empty(Directory.GetFiles(directory));
    }

    [Fact]
    public void FolderAndMessageGrowthSurvivesReopenAndFurtherWrites()
    {
        string path = PathFor("growth.pst");
        string body = new string('ä', 24000);
        var file = PSTFile.Create(path);
        try
        {
            file.BeginSavingChanges();
            for (int i = 0; i < 48; i++)
            {
                var folder = file.TopOfPersonalFolders.CreateChildFolder("Folder " + i, FolderItemTypeName.Note);
                var message = MessageObject.CreateNewMessage(file, FolderItemTypeName.Note, folder.NodeID);
                message.PC.SetStringProperty(PropertyID.PidTagSubject, "Message " + i);
                message.PC.SetStringProperty(PropertyID.PidTagBody, body);
                message.SaveChanges();
                folder.AddMessage(message);
                folder.SaveChanges();
                if (i % 8 == 0) file.CommitChanges();
            }
            file.EndSavingChanges();
            Assert.True(file.BaseStream.Length > 2_000_000);
        }
        finally { file.CloseFile(); }
        file = new PSTFile(path);
        try
        {
            Assert.Equal(49, file.TopOfPersonalFolders.ChildFolderCount);
            for (int i = 0; i < 48; i++)
            {
                var folder = file.TopOfPersonalFolders.FindChildFolder("Folder " + i);
                Assert.Equal(1, folder.MessageCount);
                Assert.Equal("Message " + i, folder.GetMessage(0).PC.GetStringProperty(PropertyID.PidTagSubject));
                Assert.Equal(body, folder.GetMessage(0).PC.GetStringProperty(PropertyID.PidTagBody));
            }
            file.BeginSavingChanges();
            file.TopOfPersonalFolders.CreateChildFolder("After reopen", FolderItemTypeName.Contact);
            file.EndSavingChanges();
        }
        finally { file.CloseFile(); }
        file = new PSTFile(path, FileAccess.Read);
        try { Assert.NotNull(file.TopOfPersonalFolders.FindChildFolder("After reopen")); }
        finally { file.CloseFile(); }
    }
}
