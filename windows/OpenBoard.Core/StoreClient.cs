using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace OpenBoard.Core;

/// <summary>Reads and writes the SQLite store through the Rust core DLL.</summary>
public static partial class StoreClient
{
    public static string DefaultStorePath()
    {
        var raw = NativeMethods.openboard_default_store_path();
        try
        {
            return Marshal.PtrToStringUTF8(raw) ?? string.Empty;
        }
        finally
        {
            NativeMethods.openboard_string_free(raw);
        }
    }

    public static IReadOnlyList<ProjectSummary> LoadProjects(string storePath) =>
        DeserializeList(InvokeRead(storePath, NativeMethods.openboard_projects_json));

    public static IReadOnlyList<ProjectSummary> LoadAllProjects(string storePath, bool includeArchived = true) =>
        DeserializeList(InvokeRead(storePath, path =>
            NativeMethods.openboard_projects_all_json(path, (byte)(includeArchived ? 1 : 0))));

    public static IReadOnlyList<ProjectSummary> CreateProject(string storePath, string name)
    {
        NativeUtf8.Pin(name, out var nameHandle);
        try
        {
            return DeserializeList(Invoke(storePath, path =>
                NativeMethods.openboard_create_project(path, nameHandle.AddrOfPinnedObject())));
        }
        finally
        {
            nameHandle.Free();
        }
    }

    /// <summary>Creates a project with this key; an empty key lets the core choose one from the name.</summary>
    public static IReadOnlyList<ProjectSummary> CreateProject(string storePath, string name, string key)
    {
        NativeUtf8.Pin(name, out var nameHandle);
        NativeUtf8.Pin(key, out var keyHandle);
        try
        {
            return DeserializeList(Invoke(storePath, path =>
                NativeMethods.openboard_create_project_with_key(
                    path, nameHandle.AddrOfPinnedObject(), keyHandle.AddrOfPinnedObject())));
        }
        finally
        {
            nameHandle.Free();
            keyHandle.Free();
        }
    }

    /// <summary>The key a project with this name would get.</summary>
    public static string SuggestProjectKey(string storePath, string name) =>
        WithOne(name, nameUtf8 =>
        {
            var json = InvokeRead(storePath, path => NativeMethods.openboard_suggest_project_key(path, nameUtf8));
            ThrowIfError(json);
            return JsonSerializer.Deserialize(json, StoreJsonContext.Default.String) ?? string.Empty;
        });

    public static IReadOnlyList<PinSummary> LoadPins(string storePath, string projectId) =>
        WithOne(projectId, projectIdUtf8 =>
            DeserializePinList(InvokeRead(storePath, path =>
                NativeMethods.openboard_pins_json(path, projectIdUtf8))));

    public static IReadOnlyList<PinSummary> PinItem(
        string storePath,
        string projectId,
        string kind,
        string itemId)
    {
        NativeUtf8.Pin(kind, out var kindHandle);
        NativeUtf8.Pin(itemId, out var itemHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializePinList(Invoke(storePath, path =>
                    NativeMethods.openboard_pin_item(
                        path,
                        projectIdUtf8,
                        kindHandle.AddrOfPinnedObject(),
                        itemHandle.AddrOfPinnedObject()))));
        }
        finally
        {
            itemHandle.Free();
            kindHandle.Free();
        }
    }

    public static IReadOnlyList<PinSummary> UnpinItem(
        string storePath,
        string projectId,
        string kind,
        string itemId)
    {
        NativeUtf8.Pin(kind, out var kindHandle);
        NativeUtf8.Pin(itemId, out var itemHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializePinList(Invoke(storePath, path =>
                    NativeMethods.openboard_unpin_item(
                        path,
                        projectIdUtf8,
                        kindHandle.AddrOfPinnedObject(),
                        itemHandle.AddrOfPinnedObject()))));
        }
        finally
        {
            itemHandle.Free();
            kindHandle.Free();
        }
    }

    public static BoardSnapshot CreateLane(
        string storePath,
        string projectId,
        string name,
        string status = "doing")
    {
        NativeUtf8.Pin(name, out var nameHandle);
        NativeUtf8.Pin(status, out var statusHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializeBoard(Invoke(storePath, path =>
                    NativeMethods.openboard_create_lane(
                        path,
                        projectIdUtf8,
                        nameHandle.AddrOfPinnedObject(),
                        statusHandle.AddrOfPinnedObject()))));
        }
        finally
        {
            statusHandle.Free();
            nameHandle.Free();
        }
    }

    public static BoardSnapshot RenameLane(
        string storePath,
        string projectId,
        string laneId,
        string name)
    {
        NativeUtf8.Pin(laneId, out var laneHandle);
        NativeUtf8.Pin(name, out var nameHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializeBoard(Invoke(storePath, path =>
                    NativeMethods.openboard_rename_lane(
                        path,
                        projectIdUtf8,
                        laneHandle.AddrOfPinnedObject(),
                        nameHandle.AddrOfPinnedObject()))));
        }
        finally
        {
            nameHandle.Free();
            laneHandle.Free();
        }
    }

    public static BoardSnapshot SetLaneStatus(
        string storePath,
        string projectId,
        string laneId,
        string status)
    {
        NativeUtf8.Pin(laneId, out var laneHandle);
        NativeUtf8.Pin(status, out var statusHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializeBoard(Invoke(storePath, path =>
                    NativeMethods.openboard_set_lane_status(
                        path,
                        projectIdUtf8,
                        laneHandle.AddrOfPinnedObject(),
                        statusHandle.AddrOfPinnedObject()))));
        }
        finally
        {
            statusHandle.Free();
            laneHandle.Free();
        }
    }

    public static BoardSnapshot MoveLane(
        string storePath,
        string projectId,
        string laneId,
        uint index)
    {
        NativeUtf8.Pin(laneId, out var laneHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializeBoard(Invoke(storePath, path =>
                    NativeMethods.openboard_move_lane(
                        path,
                        projectIdUtf8,
                        laneHandle.AddrOfPinnedObject(),
                        index))));
        }
        finally
        {
            laneHandle.Free();
        }
    }

    public static BoardSnapshot DeleteLane(
        string storePath,
        string projectId,
        string laneId,
        string moveTasksToLaneId)
    {
        NativeUtf8.Pin(laneId, out var laneHandle);
        NativeUtf8.Pin(moveTasksToLaneId, out var targetHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializeBoard(Invoke(storePath, path =>
                    NativeMethods.openboard_delete_lane(
                        path,
                        projectIdUtf8,
                        laneHandle.AddrOfPinnedObject(),
                        targetHandle.AddrOfPinnedObject()))));
        }
        finally
        {
            targetHandle.Free();
            laneHandle.Free();
        }
    }

    public static IReadOnlyList<PinSummary> MovePin(
        string storePath,
        string projectId,
        string pinId,
        uint index)
    {
        NativeUtf8.Pin(pinId, out var pinHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializePinList(Invoke(storePath, path =>
                    NativeMethods.openboard_move_pin(
                        path,
                        projectIdUtf8,
                        pinHandle.AddrOfPinnedObject(),
                        index))));
        }
        finally
        {
            pinHandle.Free();
        }
    }

    public static IReadOnlyList<ProjectSummary> SetProjectArchived(
        string storePath,
        string projectId,
        bool archived) =>
        WithOne(projectId, projectIdUtf8 =>
            DeserializeList(Invoke(storePath, path =>
                NativeMethods.openboard_set_project_archived(path, projectIdUtf8, (byte)(archived ? 1 : 0)))));

    public static IReadOnlyList<ProjectSummary> MoveProject(
        string storePath,
        string projectId,
        uint index) =>
        WithOne(projectId, projectIdUtf8 =>
            DeserializeList(Invoke(storePath, path =>
                NativeMethods.openboard_move_project(path, projectIdUtf8, index))));

    public static IReadOnlyList<ProjectSummary> UpdateProject(string storePath, UpdateProjectThemeRequest request) =>
        UpdateProjectTheme(storePath, request);

    public static IReadOnlyList<ProjectSummary> UpdateProjectTheme(string storePath, UpdateProjectThemeRequest request)
    {
        var json = JsonSerializer.Serialize(request);
        NativeUtf8.Pin(json, out var jsonHandle);
        try
        {
            return DeserializeList(Invoke(storePath, path =>
                NativeMethods.openboard_update_project_json(path, jsonHandle.AddrOfPinnedObject())));
        }
        finally
        {
            jsonHandle.Free();
        }
    }

    public static BoardSnapshot LoadBoard(string storePath, string projectId) =>
        DeserializeBoard(InvokeRead(storePath, path =>
        {
            NativeUtf8.Pin(projectId, out var projectHandle);
            try
            {
                return NativeMethods.openboard_board_json(path, projectHandle.AddrOfPinnedObject());
            }
            finally
            {
                projectHandle.Free();
            }
        }));

    public static BoardSnapshot CreateTask(string storePath, string laneId, string title, bool atTop = true) =>
        WithTwo(laneId, title, (lane, titleUtf8) =>
            DeserializeBoard(Invoke(storePath, path =>
                NativeMethods.openboard_create_task_at(path, lane, titleUtf8, atTop))));

    public static TaskSummary CreateTaskWithFields(string storePath, string projectId, string laneId, SaveTaskRequest request, bool atTop)
    {
        var payload = JsonSerializer.Serialize(request, StoreJsonContext.Default.SaveTaskRequest);
        NativeUtf8.Pin(projectId, out var projectHandle);
        NativeUtf8.Pin(laneId, out var laneHandle);
        NativeUtf8.Pin(payload, out var payloadHandle);
        try
        {
            var json = Invoke(storePath, path => NativeMethods.openboard_create_task_json(path,
                projectHandle.AddrOfPinnedObject(), laneHandle.AddrOfPinnedObject(), payloadHandle.AddrOfPinnedObject(), atTop));
            ThrowIfError(json);
            return JsonSerializer.Deserialize(json, StoreJsonContext.Default.TaskSummary)
                ?? throw new InvalidOperationException("The created work item could not be read.");
        }
        finally { payloadHandle.Free(); laneHandle.Free(); projectHandle.Free(); }
    }

    public static BoardSnapshot MoveTask(string storePath, string taskId, string laneId, uint index) =>
        WithTwo(taskId, laneId, (task, lane) =>
            DeserializeBoard(Invoke(storePath, path =>
                NativeMethods.openboard_move_task(path, task, lane, index))));

    /// <summary>Moves a task and, in the same transaction, sets what its swimlane row stands for. <paramref name="kind"/> is
    /// "module", "priority" or "label" (null for a plain move); null or empty ids clear the module or label.</summary>
    public static BoardSnapshot MoveTaskToSwimlane(string storePath, string taskId, string laneId, uint index, string? kind, string? fromId, string? toId) =>
        WithTwo(taskId, laneId, (task, lane) => WithOptional(kind, kindUtf8 => WithOptional(fromId, fromUtf8 => WithOptional(toId, toUtf8 =>
            DeserializeBoard(Invoke(storePath, path =>
                NativeMethods.openboard_move_task_to_swimlane(path, task, lane, index, kindUtf8, fromUtf8, toUtf8)))))));

    public static BoardSnapshot UpdateTask(
        string storePath,
        string projectId,
        string taskId,
        string title,
        string notes)
    {
        NativeUtf8.Pin(projectId, out var projectHandle);
        NativeUtf8.Pin(taskId, out var taskHandle);
        NativeUtf8.Pin(title, out var titleHandle);
        NativeUtf8.Pin(notes, out var notesHandle);
        try
        {
            return DeserializeBoard(Invoke(storePath, path => NativeMethods.openboard_update_task(
                path,
                projectHandle.AddrOfPinnedObject(),
                taskHandle.AddrOfPinnedObject(),
                titleHandle.AddrOfPinnedObject(),
                notesHandle.AddrOfPinnedObject())));
        }
        finally
        {
            notesHandle.Free();
            titleHandle.Free();
            taskHandle.Free();
            projectHandle.Free();
        }
    }

    public static BoardSnapshot ArchiveTask(string storePath, string projectId, string taskId) =>
        WithTwo(projectId, taskId, (project, task) =>
            DeserializeBoard(Invoke(storePath, path =>
                NativeMethods.openboard_archive_task(path, project, task))));

    /// <summary>Hands a task held by an agent back to the board (idle); returns the task. Whoever holds it is released.</summary>
    public static TaskSummary ReleaseTask(string storePath, string taskId)
    {
        NativeUtf8.Pin(taskId, out var taskHandle);
        try
        {
            var json = Invoke(storePath, path =>
                NativeMethods.openboard_release_task(path, taskHandle.AddrOfPinnedObject(), 0, 0));
            ThrowIfError(json);
            return JsonSerializer.Deserialize(json, StoreJsonContext.Default.TaskSummary)
                ?? throw new InvalidOperationException("The released work item could not be read.");
        }
        finally { taskHandle.Free(); }
    }

    public static BoardSnapshot DeleteTask(string storePath, string projectId, string taskId) =>
        WithTwo(projectId, taskId, (project, task) =>
            DeserializeBoard(Invoke(storePath, path =>
                NativeMethods.openboard_delete_task(path, project, task))));

    public static BoardSnapshot MarkDone(string storePath, string projectId, string taskId) =>
        SetTaskStatus(storePath, projectId, taskId, "done");

    public static BoardSnapshot SetTaskStatus(string storePath, string projectId, string taskId, string status)
    {
        NativeUtf8.Pin(projectId, out var projectHandle);
        NativeUtf8.Pin(taskId, out var taskHandle);
        NativeUtf8.Pin(status, out var statusHandle);
        try
        {
            return DeserializeBoard(Invoke(storePath, path => NativeMethods.openboard_set_task_status(
                path,
                projectHandle.AddrOfPinnedObject(),
                taskHandle.AddrOfPinnedObject(),
                statusHandle.AddrOfPinnedObject())));
        }
        finally
        {
            statusHandle.Free();
            taskHandle.Free();
            projectHandle.Free();
        }
    }

    public static SearchSnapshot Search(string storePath, string query, uint limit = 40)
    {
        NativeUtf8.Pin(query, out var queryHandle);
        try
        {
            return DeserializeSearch(InvokeRead(storePath, path =>
                NativeMethods.openboard_search_json(path, queryHandle.AddrOfPinnedObject(), limit)));
        }
        finally
        {
            queryHandle.Free();
        }
    }

    public static string ExportJson(string storePath)
    {
        var json = InvokeRead(storePath, NativeMethods.openboard_export_json);
        ThrowIfError(json);
        return json;
    }

    public static BoardSnapshot SaveTask(
        string storePath,
        string projectId,
        string taskId,
        SaveTaskRequest request)
    {
        var payload = JsonSerializer.Serialize(request, StoreJsonContext.Default.SaveTaskRequest);
        NativeUtf8.Pin(projectId, out var projectHandle);
        NativeUtf8.Pin(taskId, out var taskHandle);
        NativeUtf8.Pin(payload, out var payloadHandle);
        try
        {
            return DeserializeBoard(Invoke(storePath, path => NativeMethods.openboard_save_task_json(
                path,
                projectHandle.AddrOfPinnedObject(),
                taskHandle.AddrOfPinnedObject(),
                payloadHandle.AddrOfPinnedObject())));
        }
        finally
        {
            payloadHandle.Free();
            taskHandle.Free();
            projectHandle.Free();
        }
    }

    public static IReadOnlyList<TaskSummary> LoadArchivedTasks(string storePath, string projectId) =>
        WithOne(projectId, projectIdUtf8 =>
            DeserializeTaskList(InvokeRead(storePath, path =>
                NativeMethods.openboard_archived_tasks_json(path, projectIdUtf8))));

    public static BoardSnapshot RestoreTask(string storePath, string projectId, string taskId) =>
        WithTwo(projectId, taskId, (project, task) =>
            DeserializeBoard(Invoke(storePath, path => NativeMethods.openboard_restore_task(
                path, project, task))));

    public static ProjectContext LoadProjectContext(string storePath, string projectId) =>
        WithOne(projectId, projectIdUtf8 =>
            DeserializeContext(InvokeRead(storePath, path =>
                NativeMethods.openboard_project_context_json(path, projectIdUtf8))));

    public static ProjectContext CreateLabel(
        string storePath,
        string projectId,
        string name,
        string color = "gray")
    {
        NativeUtf8.Pin(name, out var nameHandle);
        NativeUtf8.Pin(color, out var colorHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializeContext(Invoke(storePath, path =>
                    NativeMethods.openboard_create_label(
                        path,
                        projectIdUtf8,
                        nameHandle.AddrOfPinnedObject(),
                        colorHandle.AddrOfPinnedObject()))));
        }
        finally
        {
            colorHandle.Free();
            nameHandle.Free();
        }
    }

    public static ProjectContext UpdateLabel(
        string storePath,
        string projectId,
        string labelId,
        string name,
        string color = "gray")
    {
        NativeUtf8.Pin(labelId, out var idHandle);
        NativeUtf8.Pin(name, out var nameHandle);
        NativeUtf8.Pin(color, out var colorHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializeContext(Invoke(storePath, path =>
                    NativeMethods.openboard_update_label(
                        path,
                        projectIdUtf8,
                        idHandle.AddrOfPinnedObject(),
                        nameHandle.AddrOfPinnedObject(),
                        colorHandle.AddrOfPinnedObject()))));
        }
        finally
        {
            colorHandle.Free();
            nameHandle.Free();
            idHandle.Free();
        }
    }

    public static ProjectContext DeleteLabel(string storePath, string projectId, string labelId)
    {
        NativeUtf8.Pin(labelId, out var idHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializeContext(Invoke(storePath, path =>
                    NativeMethods.openboard_delete_label(
                        path,
                        projectIdUtf8,
                        idHandle.AddrOfPinnedObject()))));
        }
        finally
        {
            idHandle.Free();
        }
    }

    public static ProjectContext CreateModule(
        string storePath,
        string projectId,
        string name,
        string description = "")
    {
        NativeUtf8.Pin(name, out var nameHandle);
        NativeUtf8.Pin(description, out var descriptionHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializeContext(Invoke(storePath, path =>
                    NativeMethods.openboard_create_module(
                        path,
                        projectIdUtf8,
                        nameHandle.AddrOfPinnedObject(),
                        descriptionHandle.AddrOfPinnedObject()))));
        }
        finally
        {
            descriptionHandle.Free();
            nameHandle.Free();
        }
    }

    public static ProjectContext UpdateModule(
        string storePath,
        string projectId,
        string moduleId,
        string name,
        string description = "")
    {
        NativeUtf8.Pin(moduleId, out var idHandle);
        NativeUtf8.Pin(name, out var nameHandle);
        NativeUtf8.Pin(description, out var descriptionHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializeContext(Invoke(storePath, path =>
                    NativeMethods.openboard_update_module(
                        path,
                        projectIdUtf8,
                        idHandle.AddrOfPinnedObject(),
                        nameHandle.AddrOfPinnedObject(),
                        descriptionHandle.AddrOfPinnedObject()))));
        }
        finally
        {
            descriptionHandle.Free();
            nameHandle.Free();
            idHandle.Free();
        }
    }

    public static ProjectContext DeleteModule(string storePath, string projectId, string moduleId)
    {
        NativeUtf8.Pin(moduleId, out var idHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializeContext(Invoke(storePath, path =>
                    NativeMethods.openboard_delete_module(
                        path,
                        projectIdUtf8,
                        idHandle.AddrOfPinnedObject()))));
        }
        finally
        {
            idHandle.Free();
        }
    }

    public static ProjectContext SetModuleArchived(string storePath, string projectId, string moduleId, bool archived)
    {
        NativeUtf8.Pin(moduleId, out var idHandle);
        try
        {
            return WithOne(projectId, projectIdUtf8 =>
                DeserializeContext(Invoke(storePath, path =>
                    NativeMethods.openboard_set_module_archived(
                        path,
                        projectIdUtf8,
                        idHandle.AddrOfPinnedObject(),
                        archived))));
        }
        finally
        {
            idHandle.Free();
        }
    }

    public static string ExportProjectJson(string storePath, string projectId)
    {
        var json = WithOne(projectId, projectIdUtf8 =>
            InvokeRead(storePath, path => NativeMethods.openboard_export_project_json(path, projectIdUtf8)));
        ThrowIfError(json);
        return json;
    }

    public static IReadOnlyList<ProjectSummary> DeleteProject(string storePath, string projectId) =>
        WithOne(projectId, projectIdUtf8 =>
            DeserializeList(Invoke(storePath, path =>
                NativeMethods.openboard_delete_project(path, projectIdUtf8))));

    public static IReadOnlyList<TaskChangeEntry> LoadTaskHistory(string storePath, string taskId) =>
        WithOne(taskId, taskIdUtf8 =>
            DeserializeHistory(InvokeRead(storePath, path =>
                NativeMethods.openboard_task_history_json(path, taskIdUtf8))));

    /// <summary>Brings back the value a History entry set, as a new edit (token t&lt;seq&gt;).</summary>
    public static void RestoreChange(string storePath, long seq) =>
        ThrowIfError(WithOne("t" + seq, changeUtf8 =>
            Invoke(storePath, path => NativeMethods.openboard_restore_change(path, changeUtf8))));

    /// <summary>The local Git folder linked to the project on this PC, or null. It is per machine and never synced.</summary>
    public static string? LoadProjectRepository(string storePath, string projectId) =>
        WithOne(projectId, projectUtf8 =>
            ParseText(InvokeRead(storePath, path => NativeMethods.openboard_project_repository_json(path, projectUtf8))));

    /// <summary>Links the project to a Git repository (any folder inside it), or unlinks it for null or empty. Returns the stored root.</summary>
    public static string? SetProjectRepository(string storePath, string projectId, string? repository) =>
        WithOne(projectId, projectUtf8 => WithOptional(repository, repoUtf8 =>
            ParseText(Invoke(storePath, path => NativeMethods.openboard_set_project_repository(path, projectUtf8, repoUtf8)))));

    /// <summary>Links the task to a commit of the project's repository (a short or full ID), or unlinks it for null or empty. Returns the task.</summary>
    public static TaskSummary SetTaskCommit(string storePath, string taskId, string? commit) =>
        WithOne(taskId, taskUtf8 => WithOptional(commit, commitUtf8 =>
        {
            var json = Invoke(storePath, path => NativeMethods.openboard_set_task_commit(path, taskUtf8, commitUtf8));
            ThrowIfError(json);
            return JsonSerializer.Deserialize(json, StoreJsonContext.Default.TaskSummary)
                ?? throw new InvalidOperationException("The task could not be read.");
        }));

    /// <summary>The commit's change summary from Git (runs git: call off the UI thread).</summary>
    public static CommitDetails LoadCommitDetails(string storePath, string projectId, string commit) =>
        WithOne(projectId, projectUtf8 => WithOne(commit, commitUtf8 =>
        {
            var json = InvokeRead(storePath, path => NativeMethods.openboard_commit_details_json(path, projectUtf8, commitUtf8));
            ThrowIfError(json);
            return JsonSerializer.Deserialize(json, StoreJsonContext.Default.CommitDetails)
                ?? throw new InvalidOperationException("The commit could not be read.");
        }));

    private static string? ParseText(string json)
    {
        ThrowIfError(json);
        return JsonSerializer.Deserialize(json, StoreJsonContext.Default.String);
    }

    private static T WithOptional<T>(string? text, Func<nint, T> run)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return run(0);
        }

        return WithOne(text, run);
    }

    /// <summary>The task's links to items in other tools (connectors make them), oldest first.</summary>
    public static IReadOnlyList<OutsideLink> LoadOutsideLinks(string storePath, string taskId) =>
        WithOne(taskId, taskIdUtf8 =>
        {
            var json = InvokeRead(storePath, path => NativeMethods.openboard_outside_links_json(path, taskIdUtf8));
            ThrowIfError(json);
            return JsonSerializer.Deserialize(json, StoreJsonContext.Default.ListOutsideLink) ?? [];
        });

    /// <summary>The task's links in both directions, oldest first.</summary>
    public static IReadOnlyList<LinkSummary> LoadLinks(string storePath, string taskId) =>
        WithOne(taskId, taskIdUtf8 =>
            DeserializeLinks(InvokeRead(storePath, path =>
                NativeMethods.openboard_task_links_json(path, taskIdUtf8))));

    /// <summary>
    /// Links <paramref name="sourceId"/> to <paramref name="target"/>: a task id for blocks and relates, a URL or
    /// path for evidence. "Blocked by" is the same link with source and target swapped. Throws with the core's
    /// message when refused (itself, duplicate, loop). Returns the board of <paramref name="projectId"/>.
    /// </summary>
    public static BoardSnapshot AddLink(
        string storePath,
        string projectId,
        string sourceId,
        LinkKind kind,
        string target) =>
        ChangeLink(storePath, projectId, sourceId, kind, target, NativeMethods.openboard_add_link);

    /// <summary>Removes a link added with <see cref="AddLink"/>, by the same source, kind and target.</summary>
    public static BoardSnapshot RemoveLink(
        string storePath,
        string projectId,
        string sourceId,
        LinkKind kind,
        string target) =>
        ChangeLink(storePath, projectId, sourceId, kind, target, NativeMethods.openboard_remove_link);

    private static BoardSnapshot ChangeLink(
        string storePath,
        string projectId,
        string sourceId,
        LinkKind kind,
        string target,
        Func<nint, nint, nint, nint, nint, nint> call)
    {
        NativeUtf8.Pin(projectId, out var projectHandle);
        NativeUtf8.Pin(sourceId, out var sourceHandle);
        NativeUtf8.Pin(kind.ToWireName(), out var kindHandle);
        NativeUtf8.Pin(target, out var targetHandle);
        try
        {
            return DeserializeBoard(Invoke(storePath, path => call(
                path,
                projectHandle.AddrOfPinnedObject(),
                sourceHandle.AddrOfPinnedObject(),
                kindHandle.AddrOfPinnedObject(),
                targetHandle.AddrOfPinnedObject())));
        }
        finally
        {
            targetHandle.Free();
            kindHandle.Free();
            sourceHandle.Free();
            projectHandle.Free();
        }
    }

    public static BoardSnapshot SetTaskLabels(
        string storePath,
        string projectId,
        string taskId,
        IReadOnlyList<string> labelIds)
    {
        var labelsJson = JsonSerializer.Serialize(labelIds, StoreJsonContext.Default.ListString);
        NativeUtf8.Pin(projectId, out var projectHandle);
        NativeUtf8.Pin(taskId, out var taskHandle);
        NativeUtf8.Pin(labelsJson, out var labelsHandle);
        try
        {
            return DeserializeBoard(Invoke(storePath, path => NativeMethods.openboard_set_task_labels(
                path,
                projectHandle.AddrOfPinnedObject(),
                taskHandle.AddrOfPinnedObject(),
                labelsHandle.AddrOfPinnedObject())));
        }
        finally
        {
            labelsHandle.Free();
            taskHandle.Free();
            projectHandle.Free();
        }
    }

    public static BoardSnapshot UpdateTaskFields(
        string storePath,
        string projectId,
        string taskId,
        string? priority = null,
        string? kind = null,
        string? moduleId = null,
        bool clearModule = false,
        string? dueDate = null,
        bool clearDueDate = false)
    {
        NativeUtf8.Pin(projectId, out var projectHandle);
        NativeUtf8.Pin(taskId, out var taskHandle);
        GCHandle? priorityHandle = null;
        GCHandle? kindHandle = null;
        GCHandle? moduleHandle = null;
        GCHandle? dueHandle = null;
        try
        {
            var priorityPtr = PinOptional(priority, ref priorityHandle);
            var kindPtr = PinOptional(kind, ref kindHandle);
            var modulePtr = clearModule
                ? PinOptional(string.Empty, ref moduleHandle)
                : PinOptional(moduleId, ref moduleHandle);
            var duePtr = clearDueDate
                ? PinOptional(string.Empty, ref dueHandle)
                : PinOptional(dueDate, ref dueHandle);
            return DeserializeBoard(Invoke(storePath, path => NativeMethods.openboard_update_task_fields(
                path,
                projectHandle.AddrOfPinnedObject(),
                taskHandle.AddrOfPinnedObject(),
                priorityPtr,
                kindPtr,
                modulePtr,
                duePtr)));
        }
        finally
        {
            FreeOptional(ref dueHandle);
            FreeOptional(ref moduleHandle);
            FreeOptional(ref kindHandle);
            FreeOptional(ref priorityHandle);
            taskHandle.Free();
            projectHandle.Free();
        }
    }

    public static ImportSummary ImportJson(string storePath, string json, string mode)
    {
        NativeUtf8.Pin(json, out var jsonHandle);
        NativeUtf8.Pin(mode, out var modeHandle);
        try
        {
            return DeserializeImport(Invoke(storePath, path =>
                NativeMethods.openboard_import_json(
                    path,
                    jsonHandle.AddrOfPinnedObject(),
                    modeHandle.AddrOfPinnedObject())));
        }
        finally
        {
            modeHandle.Free();
            jsonHandle.Free();
        }
    }

    // Sync (the core's sync-net feature, on in the shipped DLL). Stop, pair, unpair, now and disable block for seconds:
    // call them off the UI thread.

    public static SyncStatus SyncStatus(string storePath) =>
        DeserializeSync(InvokeRead(storePath, NativeMethods.openboard_sync_status), StoreJsonContext.Default.SyncStatus);

    public static SyncStatus SyncEnable(string storePath, string name) =>
        WithOne(name, nameUtf8 => DeserializeSync(
            Invoke(storePath, path => NativeMethods.openboard_sync_enable(path, nameUtf8)), StoreJsonContext.Default.SyncStatus));

    /// <summary>Starts the sync service when sync is on for the store; does nothing otherwise.</summary>
    public static SyncStatus SyncStart(string storePath) =>
        DeserializeSync(InvokeRead(storePath, NativeMethods.openboard_sync_start), StoreJsonContext.Default.SyncStatus);

    public static SyncStatus SyncStop(string storePath) =>
        DeserializeSync(InvokeRead(storePath, NativeMethods.openboard_sync_stop), StoreJsonContext.Default.SyncStatus);

    public static SyncPairCode SyncPairCode(string storePath) =>
        DeserializeSync(InvokeRead(storePath, NativeMethods.openboard_sync_pair_code), StoreJsonContext.Default.SyncPairCode);

    public static SyncPaired SyncPair(string storePath, string code) =>
        WithOne(code, codeUtf8 => DeserializeSync(
            Invoke(storePath, path => NativeMethods.openboard_sync_pair(path, codeUtf8)), StoreJsonContext.Default.SyncPaired));

    public static SyncStatus SyncUnpair(string storePath, string device) =>
        WithOne(device, deviceUtf8 => DeserializeSync(
            Invoke(storePath, path => NativeMethods.openboard_sync_unpair(path, deviceUtf8)), StoreJsonContext.Default.SyncStatus));

    public static IReadOnlyList<SyncResult> SyncNow(string storePath) =>
        DeserializeSync(Invoke(storePath, NativeMethods.openboard_sync_now), StoreJsonContext.Default.ListSyncResult);

    /// <summary>Stops the service, turns sync off and forgets this PC's key. The other PCs keep their data.</summary>
    public static SyncStatus SyncDisable(string storePath) =>
        DeserializeSync(Invoke(storePath, NativeMethods.openboard_sync_disable), StoreJsonContext.Default.SyncStatus);

    /// <summary>A relay URL of the user's own (null or empty for the default) and local-network-only mode. A running service restarts.</summary>
    public static SyncStatus SyncSettings(string storePath, string? relay, bool localOnly) =>
        WithOne(new System.Text.Json.Nodes.JsonObject { ["relay"] = relay, ["local_only"] = localOnly }.ToJsonString(), jsonUtf8 => DeserializeSync(
            Invoke(storePath, path => NativeMethods.openboard_sync_settings(path, jsonUtf8)), StoreJsonContext.Default.SyncStatus));

    // An HTTP sync server (the core's sync-http-client feature). Claim, login, devices, remove, rotate and forget call
    // the server: call them off the UI thread. Code needs no network.

    /// <summary>Claims the server with its setup secret (once); returns the first sign-in code.</summary>
    public static SyncServerCode SyncServerClaim(string storePath, string url, string secret) =>
        SyncServerSignIn(storePath, url, secret: secret, code: null, NativeMethods.openboard_sync_server_claim, StoreJsonContext.Default.SyncServerCode);

    /// <summary>Signs in to the server with a code from the PC that claimed it.</summary>
    public static SyncStatus SyncServerLogin(string storePath, string url, string code) =>
        SyncServerSignIn(storePath, url, secret: null, code: code, NativeMethods.openboard_sync_server_login, StoreJsonContext.Default.SyncStatus);

    public static SyncServerCode SyncServerCode(string storePath) =>
        DeserializeSync(InvokeRead(storePath, NativeMethods.openboard_sync_server_code), StoreJsonContext.Default.SyncServerCode);

    public static SyncServerDevices SyncServerDevices(string storePath) =>
        DeserializeSync(InvokeRead(storePath, NativeMethods.openboard_sync_server_devices), StoreJsonContext.Default.SyncServerDevices);

    /// <summary>Signs a device out of the server; returns the remaining devices.</summary>
    public static SyncServerDevices SyncServerRemove(string storePath, string device) =>
        WithOne(device, deviceUtf8 => DeserializeSync(
            Invoke(storePath, path => NativeMethods.openboard_sync_server_remove(path, deviceUtf8)), StoreJsonContext.Default.SyncServerDevices));

    /// <summary>A new code seed.</summary>
    public static SyncServerCode SyncServerRotate(string storePath) =>
        DeserializeSync(InvokeRead(storePath, NativeMethods.openboard_sync_server_rotate), StoreJsonContext.Default.SyncServerCode);

    /// <summary>Signs this PC out of the server and forgets it.</summary>
    public static SyncStatus SyncServerForget(string storePath) =>
        DeserializeSync(Invoke(storePath, NativeMethods.openboard_sync_server_forget), StoreJsonContext.Default.SyncStatus);

    private static T SyncServerSignIn<T>(string storePath, string url, string? secret, string? code, Func<nint, nint, nint> native,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) where T : new() =>
        WithOne(new System.Text.Json.Nodes.JsonObject { ["url"] = url, ["secret"] = secret ?? "", ["code"] = code ?? "" }.ToJsonString(), jsonUtf8 => DeserializeSync(
            Invoke(storePath, path => native(path, jsonUtf8)), info));

    private static T DeserializeSync<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) where T : new()
    {
        ThrowIfError(json);
        return JsonSerializer.Deserialize(json, info) ?? new T();
    }

    private static T WithOne<T>(string text, Func<nint, T> run)
    {
        NativeUtf8.Pin(text, out var handle);
        try
        {
            return run(handle.AddrOfPinnedObject());
        }
        finally
        {
            handle.Free();
        }
    }

    private static nint PinOptional(string? text, ref GCHandle? handle)
    {
        if (text is null)
        {
            return 0;
        }

        handle = GCHandle.Alloc(Encoding.UTF8.GetBytes(text + "\0"), GCHandleType.Pinned);
        return handle.Value.AddrOfPinnedObject();
    }

    private static void FreeOptional(ref GCHandle? handle)
    {
        if (handle is { } pinned)
        {
            pinned.Free();
            handle = null;
        }
    }

    private static BoardSnapshot WithTwo(string first, string second, Func<nint, nint, BoardSnapshot> run)
    {
        NativeUtf8.Pin(first, out var firstHandle);
        NativeUtf8.Pin(second, out var secondHandle);
        try
        {
            return run(firstHandle.AddrOfPinnedObject(), secondHandle.AddrOfPinnedObject());
        }
        finally
        {
            secondHandle.Free();
            firstHandle.Free();
        }
    }

    /// <summary>Raised on the calling thread after any call that can change the store; readers do not raise it.</summary>
    public static event Action? Written;

    private static string InvokeRead(string storePath, Func<nint, nint> call) => Invoke(storePath, call, write: false);

    private static string Invoke(string storePath, Func<nint, nint> call, bool write = true)
    {
        var json = InvokeCore(storePath, call);
        if (write)
        {
            Written?.Invoke();
        }

        return json;
    }

    private static string InvokeCore(string storePath, Func<nint, nint> call)
    {
        try
        {
            NativeMethods.openboard_default_store_path();
        }
        catch (DllNotFoundException)
        {
            throw new InvalidOperationException(
                "openboard_core.dll was not found next to the app. Rebuild with .\\build.ps1 from the windows folder.");
        }

        NativeUtf8.Pin(storePath, out var pathHandle);
        try
        {
            var rawJson = call(pathHandle.AddrOfPinnedObject());
            try
            {
                return Marshal.PtrToStringUTF8(rawJson) ?? "[]";
            }
            finally
            {
                NativeMethods.openboard_string_free(rawJson);
            }
        }
        finally
        {
            pathHandle.Free();
        }
    }

    private static void ThrowIfError(string json)
    {
        if (json.StartsWith('{') && json.Contains("\"error\"", StringComparison.Ordinal))
        {
            using var doc = JsonDocument.Parse(json);
            // A name or title that is the word "error" also matches the cheap test above.
            if (!doc.RootElement.TryGetProperty("error", out var error)) return;
            throw new InvalidOperationException(error.GetString() ?? "unknown error");
        }
    }

    private static IReadOnlyList<ProjectSummary> DeserializeList(string json)
    {
        ThrowIfError(json);
        return JsonSerializer.Deserialize(json, StoreJsonContext.Default.ListProjectSummary) ?? [];
    }

    private static BoardSnapshot DeserializeBoard(string json)
    {
        ThrowIfError(json);
        return JsonSerializer.Deserialize(json, StoreJsonContext.Default.BoardSnapshot) ?? new BoardSnapshot();
    }

    private static SearchSnapshot DeserializeSearch(string json)
    {
        ThrowIfError(json);
        return JsonSerializer.Deserialize(json, StoreJsonContext.Default.SearchSnapshot) ?? new SearchSnapshot();
    }

    private static ImportSummary DeserializeImport(string json)
    {
        ThrowIfError(json);
        return JsonSerializer.Deserialize(json, StoreJsonContext.Default.ImportSummary) ?? new ImportSummary();
    }

    private static IReadOnlyList<PinSummary> DeserializePinList(string json)
    {
        ThrowIfError(json);
        return JsonSerializer.Deserialize(json, StoreJsonContext.Default.ListPinSummary) ?? [];
    }

    private static IReadOnlyList<LinkSummary> DeserializeLinks(string json)
    {
        ThrowIfError(json);
        return JsonSerializer.Deserialize(json, StoreJsonContext.Default.ListLinkSummary) ?? [];
    }

    private static ProjectContext DeserializeContext(string json)
    {
        ThrowIfError(json);
        return JsonSerializer.Deserialize(json, StoreJsonContext.Default.ProjectContext) ?? new ProjectContext();
    }

    private static IReadOnlyList<TaskChangeEntry> DeserializeHistory(string json)
    {
        ThrowIfError(json);
        return JsonSerializer.Deserialize(json, StoreJsonContext.Default.ListTaskChangeEntry) ?? [];
    }

    private static IReadOnlyList<TaskSummary> DeserializeTaskList(string json)
    {
        ThrowIfError(json);
        return JsonSerializer.Deserialize(json, StoreJsonContext.Default.ListTaskSummary) ?? [];
    }
}
