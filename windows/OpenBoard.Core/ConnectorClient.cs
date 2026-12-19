namespace OpenBoard.Core;

// Connectors: the core's ConnectorHub through its C ABI. Everything that runs a program or waits on one (start, stop,
// run now's first call) can take a moment: call off the UI thread. Reads do not raise StoreClient.Written.
public static partial class StoreClient
{
    public static IReadOnlyList<ConnectorInfo> Connectors(string storePath) =>
        DeserializeSync(InvokeRead(storePath, NativeMethods.openboard_connectors_json), StoreJsonContext.Default.ListConnectorInfo);

    /// <summary>Starts running connectors by their mode. False when another process (<c>openboard connector serve</c>) runs them.</summary>
    public static bool ConnectorsStart(string storePath) =>
        DeserializeSync(InvokeRead(storePath, NativeMethods.openboard_connectors_start), StoreJsonContext.Default.ConnectorStart).RunningHere;

    /// <summary>Stops every run and the scheduler; the app calls it on quit.</summary>
    public static void ConnectorsStop(string storePath) =>
        ThrowIfError(InvokeRead(storePath, NativeMethods.openboard_connectors_stop));

    /// <summary>Rises whenever a connector's state changes; reload the list when it moves.</summary>
    public static ulong ConnectorsGeneration(string storePath) =>
        DeserializeSync(InvokeRead(storePath, NativeMethods.openboard_connectors_generation), StoreJsonContext.Default.ConnectorGeneration).Generation;

    public static void ConnectorRunNow(string storePath, string id) => ConnectorCall(storePath, id, NativeMethods.openboard_connector_run_now);

    public static void ConnectorStopRun(string storePath, string id) => ConnectorCall(storePath, id, NativeMethods.openboard_connector_stop_run);

    public static string ConnectorLog(string storePath, string id) =>
        DeserializeSync(WithOne(id, idUtf8 => InvokeRead(storePath, path => NativeMethods.openboard_connector_log(path, idUtf8))),
            StoreJsonContext.Default.ConnectorLog).Log;

    /// <summary>Turns it on or off; for one project when <paramref name="projectId"/> is given.</summary>
    public static void ConnectorSetEnabled(string storePath, string id, bool enabled, string? projectId = null) =>
        WithOne(id, idUtf8 => WithOne(projectId ?? string.Empty, projectUtf8 =>
        {
            ThrowIfError(InvokeRead(storePath, path => NativeMethods.openboard_connector_set_enabled(path, idUtf8, enabled, projectUtf8)));
            return 0;
        }));

    /// <summary>A pace ("5m") or cron line of the person's own; null goes back to the connector's. A refusal throws with its reason.</summary>
    public static void ConnectorSetEvery(string storePath, string id, string? every) =>
        WithOne(id, idUtf8 => WithOne(every ?? string.Empty, everyUtf8 =>
        {
            ThrowIfError(InvokeRead(storePath, path => NativeMethods.openboard_connector_set_every(path, idUtf8, everyUtf8)));
            return 0;
        }));

    private static void ConnectorCall(string storePath, string id, Func<nint, nint, nint> native) =>
        WithOne(id, idUtf8 =>
        {
            ThrowIfError(InvokeRead(storePath, path => native(path, idUtf8)));
            return 0;
        });
}
