// SPDX-License-Identifier: LGPL-3.0-or-later
using PSTFileFormat;

public sealed class MessageWritingTests : IDisposable
{
    readonly string path = Path.Combine(Path.GetTempPath(), "pst-message-" + Guid.NewGuid().ToString("N") + ".pst");
    public void Dispose() => File.Delete(path);

    [Fact]
    public void CreateUsesOutlook2010ModeUnlessAnotherIsRequested()
    {
        using (var file = PSTFile.Create(path)) Assert.Equal(WriterCompatibilityMode.Outlook2010RTM, file.WriterCompatibilityMode);
        File.Delete(path);
        using (var file = PSTFile.Create(path, "Old", WriterCompatibilityMode.Outlook2003RTM))
            Assert.Equal(WriterCompatibilityMode.Outlook2003RTM, file.WriterCompatibilityMode);
    }

    [Fact]
    public void RecipientTypesAndDisplayListsSurviveReopen()
    {
        using (var file = PSTFile.Create(path))
        {
            file.BeginSavingChanges();
            var folder = file.TopOfPersonalFolders.CreateChildFolder("Mail", FolderItemTypeName.Note);
            var note = Note.CreateNewNote(file, folder.NodeID);
            note.AddRecipients(new List<MessageRecipient>
            {
                new("Ann", "ann@example.com", false),
                new("Bob", "bob@example.com", RecipientType.Cc),
                new("Cat", "cat@example.com", RecipientType.Bcc),
                new("Dan", "dan@example.com", RecipientType.Cc)
            });
            note.AddRecipient(new MessageRecipient("Eve", "eve@example.com", RecipientType.To));
            note.SaveChanges();
            folder.AddMessage(note);
            folder.SaveChanges();
            file.EndSavingChanges();
        }
        using (var file = new PSTFile(path, FileAccess.Read))
        {
            var message = file.TopOfPersonalFolders.FindChildFolder("Mail").GetMessage(0);
            Assert.Equal(new[] { RecipientType.To, RecipientType.Cc, RecipientType.Bcc, RecipientType.Cc, RecipientType.To },
                Enumerable.Range(0, message.RecipientCount).Select(i => message.GetRecipient(i).RecipientType));
            Assert.Equal("Ann; Eve", message.PC.GetStringProperty(PropertyID.PidTagDisplayTo));
            Assert.Equal("Bob; Dan", message.PC.GetStringProperty(PropertyID.PidTagDisplayCc));
            Assert.Equal("Cat", message.PC.GetStringProperty(PropertyID.PidTagDisplayBcc));
            Assert.Equal(65001, message.PC.GetInt32Property(PropertyID.PidTagInternetCodepage));
        }
    }

    [Fact]
    public void ManyMessagesWithRepeatedCommitsSurviveReopen()
    {
        const int count = 3000;
        using (var file = PSTFile.Create(path))
        {
            file.BeginSavingChanges();
            var folder = file.TopOfPersonalFolders.CreateChildFolder("Mail", FolderItemTypeName.Note);
            for (int i = 0; i < count; i++)
            {
                var note = Note.CreateNewNote(file, folder.NodeID);
                note.Subject = "Message " + i;
                note.SaveChanges();
                folder.AddMessage(note);
                if (i % 250 == 0) { folder.SaveChanges(); file.CommitChanges(); }
            }
            folder.SaveChanges();
            file.EndSavingChanges();
        }
        using (var file = new PSTFile(path, FileAccess.Read))
        {
            var folder = file.TopOfPersonalFolders.FindChildFolder("Mail");
            Assert.Equal(count, folder.MessageCount);
            for (int i = 0; i < count; i += 37) Assert.Equal("Message " + i, folder.GetMessage(i).Subject);
        }
        using (var file = PSTFile.OpenForRecovery(path))
        {
            file.ValidateAllocationMaps();
            file.ValidateBlocks();
            Assert.Empty(file.RecoveryReport.Issues);
        }
    }
}
