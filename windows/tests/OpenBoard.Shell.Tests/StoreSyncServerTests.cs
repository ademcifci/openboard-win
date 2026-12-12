using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class StoreSyncServerTests
{
    [Fact]
    public void Server_calls_without_a_server_say_so_and_the_status_has_none()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ob-server-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = Path.Combine(dir, "t.sqlite");
        try
        {
            StoreClient.CreateProject(store, "Website");
            Assert.Null(StoreClient.SyncStatus(store).Server);
            Assert.Throws<InvalidOperationException>(() => StoreClient.SyncServerCode(store));
            Assert.Throws<InvalidOperationException>(() => StoreClient.SyncServerDevices(store));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
