using OpenBoard_Win;
using OpenBoard.Core;

var testDirectory = Path.Combine(Path.GetTempPath(), "openboard-backup-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(testDirectory);
var firstStore = Path.Combine(testDirectory, "first.sqlite");
var secondStore = Path.Combine(testDirectory, "second.sqlite");
var project = StoreClient.CreateProject(firstStore, "Backup test").Single();
StoreClient.CreateProject(secondStore, "Other store");
var lane = StoreClient.LoadBoard(firstStore, project.Id).Lanes[0];
var request = new SaveTaskRequest { Title = "Saved task", Notes = "Original notes", Priority = "high", Kind = "bug" };
var created = StoreClient.CreateTaskWithFields(firstStore, project.Id, lane.Id, request, false);
if (created.Notes != "Original notes" || created.Kind != "bug")
    throw new Exception("Native task creation did not preserve fields.");
var external = new SaveTaskRequest { Title = created.Title, Notes = "External update", Priority = created.Priority, Kind = created.Kind, Expected = created };
StoreClient.SaveTask(firstStore, project.Id, created.Id, external);
try
{
    StoreClient.SaveTask(firstStore, project.Id, created.Id, WithExpected(created));
    throw new Exception("A stale task save was accepted.");
}
catch (InvalidOperationException error) when (error.Message.Contains("changed elsewhere", StringComparison.OrdinalIgnoreCase)) { }
var legacyFolder = Backups.Folder(firstStore);
Directory.CreateDirectory(legacyFolder);
var legacy = Path.Combine(legacyFolder, "OpenBoard legacy.json");
File.WriteAllText(legacy, "legacy");

var attachment = Path.Combine(testDirectory, "attachments", "file.txt");
Directory.CreateDirectory(Path.GetDirectoryName(attachment)!);
File.WriteAllText(attachment, "attached");
var secondBackup = Backups.Create(secondStore);
if (File.ReadAllText(Path.Combine(Backups.Folder(firstStore), "attachments", "file.txt")) != "attached")
    throw new Exception("A backup did not copy the attachment files.");
var firstBackups = new List<string>();
for (var i = 0; i < 16; i++) firstBackups.Add(Backups.Create(firstStore));

if (firstBackups.Count(File.Exists) != 14 || File.Exists(firstBackups[0]) || File.Exists(firstBackups[1]))
    throw new Exception("Retention did not keep the newest 14 backups.");
if (!File.Exists(secondBackup) || !File.Exists(legacy))
    throw new Exception("A backup belonging to another store or an older version was removed.");
if (Backups.CreateIfDue(firstStore) is not null)
    throw new Exception("A recent backup should not be repeated.");
var restoredStore = Path.Combine(testDirectory, "restored.sqlite");
StoreClient.ImportJson(restoredStore, File.ReadAllText(firstBackups[^1]), "replace");
var restoredProject = StoreClient.LoadProjects(restoredStore).Single();
var restoredTask = StoreClient.LoadBoard(restoredStore, restoredProject.Id).Tasks.Single();
if (restoredTask.Notes != "External update") throw new Exception("Backup import did not restore the latest task.");
var sample = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sample-data.json"));
var merged = StoreClient.ImportJson(secondStore, sample, "merge");
if (merged.Projects != 5 || merged.Tasks != 56 || StoreClient.LoadProjects(secondStore).Count() != 5)
    throw new Exception("Sample merge did not retain the existing project and import all sample projects.");
var beforeReplace = Backups.LastBackup(secondStore);
var replaced = Backups.Import(secondStore, sample, "replace");
if (Backups.LastBackup(secondStore) <= beforeReplace)
    throw new Exception("Replace did not back up the store first.");
var kept = Path.Combine(testDirectory, "kept.sqlite");
StoreClient.ImportJson(kept, File.ReadAllText(Directory.GetFiles(Backups.Folder(secondStore), "*.json", SearchOption.AllDirectories)
    .Where(path => Path.GetDirectoryName(path) != Backups.Folder(secondStore)).OrderBy(File.GetLastWriteTimeUtc).Last()), "replace");
if (StoreClient.LoadProjects(kept).Count() != 5)
    throw new Exception("The backup taken before Replace did not hold the replaced projects.");
if (replaced.Projects != 5 || replaced.Tasks != 56 || StoreClient.LoadProjects(secondStore).Count() != 4)
    throw new Exception("Sample replace did not replace the existing projects.");
// An unreadable data file must fail to load (the app shows its "Can't open your data" dialog) and stay untouched.
var damaged = Path.Combine(testDirectory, "damaged.sqlite");
var garbage = System.Text.Encoding.ASCII.GetBytes("this is not a sqlite database, just text that must survive");
File.WriteAllBytes(damaged, garbage);
try
{
    StoreClient.LoadProjects(damaged);
    throw new Exception("A damaged data file loaded without an error.");
}
catch (Exception error) when (error.Message != "A damaged data file loaded without an error.") { }
if (!File.ReadAllBytes(damaged).SequenceEqual(garbage))
    throw new Exception("Loading a damaged data file changed it.");

Console.WriteLine($"Backup retention checks passed. Test files: {testDirectory}");

static SaveTaskRequest WithExpected(TaskSummary task) => new()
{
    Title = "Stale edit", Notes = task.Notes, Priority = task.Priority, Kind = task.Kind, Expected = task,
};

namespace OpenBoard_Win
{
    internal static class AppPreferences
    {
        public static bool AutomaticBackups { get; set; } = true;
        public static long LastBackupUtc { get; set; }
    }
}
