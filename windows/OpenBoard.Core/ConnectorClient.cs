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

    /// <summary>What adding the connector in <paramref name="folder"/> would do. Changes nothing.</summary>
    public static ConnectorProposal ConnectorInspect(string storePath, string folder) =>
        DeserializeSync(WithOne(folder, folderUtf8 => InvokeRead(storePath, path => NativeMethods.openboard_connector_inspect_json(path, folderUtf8))),
            StoreJsonContext.Default.ConnectorProposal);

    public static ConnectorInfo ConnectorAdd(string storePath, string folder) =>
        DeserializeSync(WithOne(folder, folderUtf8 => InvokeRead(storePath, path => NativeMethods.openboard_connector_add(path, folderUtf8))),
            StoreJsonContext.Default.ConnectorInfo);

    /// <summary>Removes it. Returns why tidying up outside OpenBoard failed, or empty. Up to 30 s: off the UI thread.</summary>
    public static string ConnectorRemove(string storePath, string id) =>
        DeserializeSync(WithOne(id, idUtf8 => InvokeRead(storePath, path => NativeMethods.openboard_connector_remove(path, idUtf8))),
            StoreJsonContext.Default.ConnectorUntidy).Untidy;

    /// <summary>Back to just added: settings, secrets and what it keeps are deleted, and it is off. Answers as remove.</summary>
    public static string ConnectorReset(string storePath, string id) =>
        DeserializeSync(WithOne(id, idUtf8 => InvokeRead(storePath, path => NativeMethods.openboard_connector_reset(path, idUtf8))),
            StoreJsonContext.Default.ConnectorUntidy).Untidy;

    /// <summary>Saves one setting; <paramref name="valueJson"/> null clears it. A refusal throws with its reason.</summary>
    public static void ConnectorSetValue(string storePath, string id, string key, string? valueJson, string? projectId = null) =>
        WithOne(id, idUtf8 => WithOne(key, keyUtf8 => WithOne(valueJson ?? string.Empty, valueUtf8 => WithOne(projectId ?? string.Empty, projectUtf8 =>
        {
            ThrowIfError(InvokeRead(storePath, path => NativeMethods.openboard_connector_set_value(path, idUtf8, keyUtf8, valueUtf8, projectUtf8)));
            return 0;
        }))));

    /// <summary>Validate. Runs the program: off the UI thread.</summary>
    public static ConnectorAnswer ConnectorCheck(string storePath, string id) =>
        DeserializeSync(WithOne(id, idUtf8 => InvokeRead(storePath, path => NativeMethods.openboard_connector_check(path, idUtf8))),
            StoreJsonContext.Default.ConnectorAnswer);

    /// <summary>The choices of an options_from menu. Runs the program: off the UI thread.</summary>
    public static IReadOnlyList<ConnectorOption> ConnectorOptions(string storePath, string id, string name) =>
        DeserializeSync(WithOne(id, idUtf8 => WithOne(name, nameUtf8 => InvokeRead(storePath, path => NativeMethods.openboard_connector_options_json(path, idUtf8, nameUtf8)))),
            StoreJsonContext.Default.ListConnectorOption);

    /// <summary>One action, with the chosen file or folder (null for none). Runs the program: off the UI thread.</summary>
    public static ConnectorAnswer ConnectorRunAction(string storePath, string id, string action, string? input) =>
        DeserializeSync(WithOne(id, idUtf8 => WithOne(action, actionUtf8 => WithOne(input ?? string.Empty, inputUtf8 =>
            InvokeRead(storePath, path => NativeMethods.openboard_connector_run_action(path, idUtf8, actionUtf8, inputUtf8))))),
            StoreJsonContext.Default.ConnectorAnswer);

    /// <summary>What the connector holds for one project: whether it is on there, and its project settings.</summary>
    public static ConnectorProjectInfo ConnectorProject(string storePath, string id, string projectId) =>
        DeserializeSync(WithOne(id, idUtf8 => WithOne(projectId, projectUtf8 =>
            InvokeRead(storePath, path => NativeMethods.openboard_connector_project_json(path, idUtf8, projectUtf8)))),
            StoreJsonContext.Default.ConnectorProjectInfo);

    private static void ConnectorCall(string storePath, string id, Func<nint, nint, nint> native) =>
        WithOne(id, idUtf8 =>
        {
            ThrowIfError(InvokeRead(storePath, path => native(path, idUtf8)));
            return 0;
        });
}
