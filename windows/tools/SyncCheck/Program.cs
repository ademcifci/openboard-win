// Two stores in one process pair over loopback (no relay, no DNS), sync both ways, unpair and turn sync off.
// Needs openboard_core.dll built with sync-net (.\build.ps1 copies it to runtimes\). Leaves no Credential Manager entries.
using System.Diagnostics;
using OpenBoard.Core;

Environment.SetEnvironmentVariable("OPENBOARD_SYNC_LOCAL", "1");
var dir = Path.Combine(Path.GetTempPath(), "openboard-sync-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
var a = Path.Combine(dir, "a.sqlite");
var b = Path.Combine(dir, "b.sqlite");
try
{
    var pa = StoreClient.CreateProject(a, "Board A").Single();
    var pb = StoreClient.CreateProject(b, "Board B").Single();
    AddTask(a, pa.Id, "task on a");
    AddTask(b, pb.Id, "task on b");

    Check(!StoreClient.SyncStatus(a).Enabled, "sync starts off");
    Check(StoreClient.SyncStatus(a).Name.Length > 0, "the off status offers a default name");
    var sa = StoreClient.SyncEnable(a, "PC A");
    var sb = StoreClient.SyncEnable(b, "PC B");
    Check(sa.Enabled && sa.Name == "PC A" && !sa.Running && sb.Name == "PC B", "enable names the PC and does not start it");
    Check(StoreClient.SyncStart(a).Running && StoreClient.SyncStart(b).Running, "start");
    Check(StoreClient.SyncStart(a).Running, "a second start is a no-op");
    try { StoreClient.SyncSettings(a, "not a url", false); throw new Exception("A bad relay address was accepted."); }
    catch (InvalidOperationException) { }
    var set = StoreClient.SyncSettings(a, "https://relay.example.com/", true);
    Check(set.Relay == "https://relay.example.com/" && set.LocalOnly && set.Running, "network settings are kept and the service restarts");
    var reset = StoreClient.SyncSettings(a, "", false);
    Check(reset.Relay is null && !reset.LocalOnly && reset.Running, "network settings go back to the default");

    var code = StoreClient.SyncPairCode(a);
    Check(code.Code.StartsWith("ob1-") && code.Expires > DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "pairing code");
    Check(StoreClient.SyncPair(b, code.Code).Name == "PC A", "pair names the other PC");
    var deviceOfB = Wait("A to list B", () => StoreClient.SyncStatus(a).Peers.FirstOrDefault(p => p.Name == "PC B"))!.Device;
    try { StoreClient.SyncPair(b, code.Code); throw new Exception("A used code was accepted."); }
    catch (InvalidOperationException) { }
    try { StoreClient.SyncPair(b, "nonsense"); throw new Exception("Nonsense was accepted as a code."); }
    catch (InvalidOperationException) { }

    AddTask(a, pa.Id, "second on a");
    AddTask(b, pb.Id, "second on b");
    Check(StoreClient.SyncNow(b).All(r => r.Synced), "sync now from b");
    Check(StoreClient.SyncNow(a).All(r => r.Synced), "sync now from a");
    string[] expected = ["second on a", "second on b", "task on a", "task on b"];
    Wait("both stores to hold all four tasks", () => Titles(a).SequenceEqual(expected) && Titles(b).SequenceEqual(expected) ? "ok" : null);
    Check(StoreClient.SyncStatus(a).Peers.Single().Online, "the peer shows online");

    // What the open board does: poll LoadBoard once a second while sync runs; the data version must move on a remote edit.
    var seenVersion = StoreClient.LoadBoard(b, pa.Id).DataVersion;
    AddTask(a, pa.Id, "live on a");
    var moved = false;
    for (var i = 0; i < 20 && !moved; i++)
    {
        Thread.Sleep(1000);
        var board = StoreClient.LoadBoard(b, pa.Id);
        moved = board.Tasks.Any(t => t.Title == "live on a") && board.DataVersion != seenVersion;
    }
    Check(moved, "a remote edit shows up on B's polled board with a new data version");

    StoreClient.SyncUnpair(a, deviceOfB);
    Check(StoreClient.SyncStatus(a).Peers.Count == 0, "unpair removes the peer");
    Wait("B to hear about it", () => StoreClient.SyncStatus(b).Peers.Count == 0 ? "ok" : null);

    Check(!StoreClient.SyncDisable(a).Enabled && !StoreClient.SyncDisable(b).Enabled, "disable");
    string[] final = ["live on a", .. expected];
    Check(Titles(a).SequenceEqual(final) && Titles(b).SequenceEqual(final), "the projects stay after turning sync off");
    Check(!StoreClient.SyncStop(a).Running, "stop with nothing running is fine");
}
finally
{
    // Also on failure: a left-over entry would outlive the temp folder.
    foreach (var store in new[] { a, b })
        try { if (File.Exists(store)) StoreClient.SyncDisable(store); } catch { }
}

var listed = Cmdkey();
Check(!listed.Contains(Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase), "Credential Manager entries removed");
try { Directory.Delete(dir, true); } catch { /* the DLL may still hold the files for a moment */ }
Console.WriteLine("Sync checks passed.");

static void AddTask(string store, string projectId, string title) =>
    StoreClient.CreateTask(store, StoreClient.LoadBoard(store, projectId).Lanes[0].Id, title);

static string[] Titles(string store) =>
    StoreClient.LoadAllProjects(store, true)
        .SelectMany(p => StoreClient.LoadBoard(store, p.Id).Tasks.Select(t => t.Title))
        .Order(StringComparer.Ordinal).ToArray();

static void Check(bool ok, string what)
{
    if (!ok) throw new Exception("Sync check failed: " + what);
}

static T Wait<T>(string what, Func<T?> probe) where T : class
{
    var until = DateTime.UtcNow.AddSeconds(30);
    while (DateTime.UtcNow < until)
    {
        if (probe() is { } found) return found;
        Thread.Sleep(200);
    }
    throw new Exception("Sync check timed out waiting for " + what);
}

static string Cmdkey()
{
    using var p = Process.Start(new ProcessStartInfo("cmdkey", "/list") { RedirectStandardOutput = true, UseShellExecute = false })!;
    var text = p.StandardOutput.ReadToEnd();
    p.WaitForExit();
    return text;
}
