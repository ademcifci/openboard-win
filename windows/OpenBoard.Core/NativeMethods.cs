using System.Runtime.InteropServices;

namespace OpenBoard.Core;

internal static class NativeMethods
{
    private const string LibraryName = "openboard_core.dll";

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_default_store_path();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_projects_json(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_projects_all_json(nint pathUtf8, byte includeArchived);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_set_project_archived(nint pathUtf8, nint projectIdUtf8, byte archived);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_move_project(nint pathUtf8, nint projectIdUtf8, uint index);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_create_project(nint pathUtf8, nint nameUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_suggest_project_key(nint pathUtf8, nint nameUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_create_project_with_key(nint pathUtf8, nint nameUtf8, nint keyUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_update_project_json(nint pathUtf8, nint jsonUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_board_json(nint pathUtf8, nint projectIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_create_task(nint pathUtf8, nint laneIdUtf8, nint titleUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_create_task_at(nint pathUtf8, nint laneIdUtf8, nint titleUtf8, [MarshalAs(UnmanagedType.I1)] bool atTop);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_create_task_json(nint path, nint projectId, nint laneId, nint payload, [MarshalAs(UnmanagedType.I1)] bool atTop);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_move_task(nint pathUtf8, nint taskIdUtf8, nint laneIdUtf8, uint index);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_move_task_to_swimlane(nint pathUtf8, nint taskIdUtf8, nint laneIdUtf8, uint index, nint kindUtf8, nint fromIdUtf8, nint toIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_update_task(
        nint pathUtf8,
        nint projectIdUtf8,
        nint taskIdUtf8,
        nint titleUtf8,
        nint notesUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_search_json(nint pathUtf8, nint queryUtf8, uint limit);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_export_json(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_import_json(nint pathUtf8, nint jsonUtf8, nint modeUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_archive_task(nint pathUtf8, nint projectIdUtf8, nint taskIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_release_task(nint pathUtf8, nint taskIdUtf8, nint agentUtf8, nint claimUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_restore_change(nint pathUtf8, nint changeUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_outside_links_json(nint pathUtf8, nint taskIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_project_repository_json(nint pathUtf8, nint projectIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_set_project_repository(nint pathUtf8, nint projectIdUtf8, nint repositoryUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_set_task_commit(nint pathUtf8, nint taskIdUtf8, nint commitUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_commit_details_json(nint pathUtf8, nint projectIdUtf8, nint commitUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_delete_task(nint pathUtf8, nint projectIdUtf8, nint taskIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_set_task_status(
        nint pathUtf8,
        nint projectIdUtf8,
        nint taskIdUtf8,
        nint statusUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_save_task_json(
        nint pathUtf8,
        nint projectIdUtf8,
        nint taskIdUtf8,
        nint payloadJsonUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_archived_tasks_json(nint pathUtf8, nint projectIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_restore_task(nint pathUtf8, nint projectIdUtf8, nint taskIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_project_context_json(nint pathUtf8, nint projectIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_create_label(
        nint pathUtf8,
        nint projectIdUtf8,
        nint nameUtf8,
        nint colorUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_update_label(
        nint pathUtf8,
        nint projectIdUtf8,
        nint labelIdUtf8,
        nint nameUtf8,
        nint colorUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_delete_label(
        nint pathUtf8,
        nint projectIdUtf8,
        nint labelIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_create_module(
        nint pathUtf8,
        nint projectIdUtf8,
        nint nameUtf8,
        nint descriptionUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_update_module(
        nint pathUtf8,
        nint projectIdUtf8,
        nint moduleIdUtf8,
        nint nameUtf8,
        nint descriptionUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_delete_module(
        nint pathUtf8,
        nint projectIdUtf8,
        nint moduleIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_set_module_archived(
        nint pathUtf8,
        nint projectIdUtf8,
        nint moduleIdUtf8,
        [MarshalAs(UnmanagedType.I1)] bool archived);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_export_project_json(nint pathUtf8, nint projectIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_delete_project(nint pathUtf8, nint projectIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_pins_json(nint pathUtf8, nint projectIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_pin_item(
        nint pathUtf8,
        nint projectIdUtf8,
        nint kindUtf8,
        nint itemIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_unpin_item(
        nint pathUtf8,
        nint projectIdUtf8,
        nint kindUtf8,
        nint itemIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_create_lane(
        nint pathUtf8,
        nint projectIdUtf8,
        nint nameUtf8,
        nint statusUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_rename_lane(
        nint pathUtf8,
        nint projectIdUtf8,
        nint laneIdUtf8,
        nint nameUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_set_lane_status(
        nint pathUtf8,
        nint projectIdUtf8,
        nint laneIdUtf8,
        nint statusUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_move_lane(
        nint pathUtf8,
        nint projectIdUtf8,
        nint laneIdUtf8,
        uint index);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_delete_lane(
        nint pathUtf8,
        nint projectIdUtf8,
        nint laneIdUtf8,
        nint moveTasksToUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_move_pin(
        nint pathUtf8,
        nint projectIdUtf8,
        nint pinIdUtf8,
        uint index);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_task_history_json(nint pathUtf8, nint taskIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_task_links_json(nint pathUtf8, nint taskIdUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_add_link(
        nint pathUtf8,
        nint projectIdUtf8,
        nint sourceIdUtf8,
        nint kindUtf8,
        nint targetUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_remove_link(
        nint pathUtf8,
        nint projectIdUtf8,
        nint sourceIdUtf8,
        nint kindUtf8,
        nint targetUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_set_task_labels(
        nint pathUtf8,
        nint projectIdUtf8,
        nint taskIdUtf8,
        nint labelIdsJsonUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_update_task_fields(
        nint pathUtf8,
        nint projectIdUtf8,
        nint taskIdUtf8,
        nint priorityUtf8,
        nint kindUtf8,
        nint moduleIdUtf8,
        nint dueDateUtf8);

    // Connectors (core/src/ffi_windows/connectors.rs): a thin layer over upstream's ConnectorHub.
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connectors_json(nint pathUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_json(nint pathUtf8, nint idUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_run_now(nint pathUtf8, nint idUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_stop_run(nint pathUtf8, nint idUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_log(nint pathUtf8, nint idUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_set_enabled(nint pathUtf8, nint idUtf8, [MarshalAs(UnmanagedType.I1)] bool enabled, nint projectIdUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_set_every(nint pathUtf8, nint idUtf8, nint everyUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_inspect_json(nint pathUtf8, nint folderUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_add(nint pathUtf8, nint folderUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_remove(nint pathUtf8, nint idUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_reset(nint pathUtf8, nint idUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_set_value(nint pathUtf8, nint idUtf8, nint keyUtf8, nint valueJsonUtf8, nint projectIdUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_check(nint pathUtf8, nint idUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_options_json(nint pathUtf8, nint idUtf8, nint nameUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_run_action(nint pathUtf8, nint idUtf8, nint actionUtf8, nint inputUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connector_project_json(nint pathUtf8, nint idUtf8, nint projectIdUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connectors_start(nint pathUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connectors_stop(nint pathUtf8);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)] public static extern nint openboard_connectors_generation(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_status(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_enable(nint pathUtf8, nint nameUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_start(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_stop(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_pair_code(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_pair(nint pathUtf8, nint codeUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_unpair(nint pathUtf8, nint deviceUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_now(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_disable(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_settings(nint pathUtf8, nint jsonUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_server_claim(nint pathUtf8, nint jsonUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_server_login(nint pathUtf8, nint jsonUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_server_code(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_server_devices(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_server_remove(nint pathUtf8, nint deviceUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_server_rotate(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint openboard_sync_server_forget(nint pathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void openboard_string_free(nint value);
}
