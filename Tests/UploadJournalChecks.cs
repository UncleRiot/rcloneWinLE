using System.Text.Json;
using RcloneWinLE.Core;

internal static class UploadJournalChecks
{
    public static void Run(Action<bool, string> check)
    {
        string folder = Directory.CreateTempSubdirectory("rcloneWinLE-journal").FullName;
        try
        {
            string file = Path.Combine(folder, UploadJournal.FileName);
            var drive = Guid.NewGuid();
            DateTimeOffset first = DateTimeOffset.UtcNow, second = first.AddHours(1);
            List<TrayTransfer> items = [new("a.zip", TransferDirection.Upload, 10) { FullPath = "c2/a.zip", Size = 100, Phase = TransferPhase.Active }];
            using (var queue = JsonDocument.Parse("""{"queue":[{"name":"c2/a.zip","id":1,"uploading":true,"size":100},{"name":"c2/b.zip","id":2,"uploading":false,"size":7}]}"""))
                TrayTransferStatus.MergeQueue(items, queue.RootElement);
            check(items.Count == 2 && items.All(i => i.Queued), "Queue entries are marked, running ones too");

            var journal = new UploadJournal(file);
            journal.Observe(drive, "x:", first, items);
            journal.Observe(drive, "x:", first, [new("n", TransferDirection.Upload, 1) { FullPath = "not-queued", Size = 1 }]);
            journal.Save();
            journal = new UploadJournal(file);
            check(journal.For(drive).Count() == 2, "Open uploads survive a restart");
            check(journal.Due(drive, "x:", items, first, 10).Count == 0, "Nothing is looked up while it is still uploading");

            JournalEntry Entry(string path) => journal.For(drive).Single(e => e.Path == path);
            journal.Report(Entry("c2/a.zip"), 100, true, second, second);
            check(journal.For(drive).Single().Path == "c2/b.zip", "Right size at the remote confirms");

            var now = second;
            check(!journal.Report(Entry("c2/b.zip"), null, false, second, now), "First miss is not reported yet");
            journal.Report(Entry("c2/b.zip"), 3, true, second, now);
            check(journal.Report(Entry("c2/b.zip"), null, false, second, now) && Entry("c2/b.zip").Missing, "Missing after three looks, also from an earlier session");
            journal.Save();
            check(new UploadJournal(file).For(drive).Single().Missing, "Missing stays after a restart");
            journal.Report(Entry("c2/b.zip"), 7, true, second, now);
            check(!journal.For(drive).Any(), "Arriving later clears it");

            journal.Observe(drive, "x:", second, items);
            journal.Report(Entry("c2/a.zip"), null, false, second, now);
            check(journal.For(drive).Single().Path == "c2/b.zip", "Deleted or renamed in this session is forgotten");
            check(journal.Due(drive, "y:", [], now, 10).Count == 0 && !journal.For(drive).Any(), "Another remote drops old entries");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
