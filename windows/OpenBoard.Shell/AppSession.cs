using OpenBoard.Core;

namespace OpenBoard.Shell;

/// <summary>Shared project/board selection between pages (like <c>AppModel</c> on macOS).</summary>
public sealed class AppSession
{
    private int _deferRefreshDepth;
    private bool _inspectorDirty;
    private bool _pendingExternalRefresh;

    public ProjectNavigationArgs? Project { get; private set; }
    public BoardSnapshot? Board { get; private set; }
    public TaskSummary? SelectedTask { get; private set; }
    public bool BoardListView { get; private set; }
    /// <summary>Change it only through the session, which raises <see cref="BoardDisplayChanged"/>.</summary>
    public BoardFilters Filters { get; } = new();
    public string? ModuleFilterId => Filters.ModuleId;
    public HashSet<string> LabelFilterIds => Filters.LabelIds;
    public string? LabelFilterId => LabelFilterIds.Count == 1 ? LabelFilterIds.First() : null;
    public long DataVersion { get; private set; } = -1;

    public event Action? Changed;
    public event Action<BoardSnapshot>? BoardUpdated;
    public event Action? BoardDisplayChanged;

    /// <summary>Raised on the UI thread after any save; pages that show store data reload from it.</summary>
    public event Action? StoreWritten;

    public void NotifyStoreWritten() => StoreWritten?.Invoke();

    public void NotifyBoardDisplayRefresh() => BoardDisplayChanged?.Invoke();

    public bool ShouldDeferExternalRefresh() =>
        _deferRefreshDepth > 0 || _inspectorDirty || _dragActive;

    public bool InspectorHasUnsavedChanges => _inspectorDirty;

    public bool DragActive
    {
        get => _dragActive;
        set
        {
            _dragActive = value;
            FlushPendingExternalBoard();
        }
    }

    private bool _dragActive;

    public void PushDeferRefresh() => _deferRefreshDepth++;

    public void PopDeferRefresh()
    {
        _deferRefreshDepth = Math.Max(0, _deferRefreshDepth - 1);
        FlushPendingExternalBoard();
    }

    public void SetInspectorDirty(bool dirty)
    {
        if (_inspectorDirty == dirty)
        {
            return;
        }

        _inspectorDirty = dirty;
        if (!dirty && _pendingExternalRefresh && Board is not null)
        {
            _pendingExternalRefresh = false;
            BoardUpdated?.Invoke(Board);
        }
    }

    /// <summary>Filters are remembered per project; the host supplies the storage.</summary>
    public Func<string, BoardFilterState?>? LoadFilters { get; set; }
    public Action<string, BoardFilterState?>? SaveFilters { get; set; }

    private void FiltersChanged()
    {
        if (Project is { } project) SaveFilters?.Invoke(project.Project.Id, Filters.Save());
        BoardDisplayChanged?.Invoke();
    }

    public void SetProject(ProjectNavigationArgs? project)
    {
        Project = project;
        Board = null;
        SelectedTask = null;
        DataVersion = -1;
        Filters.Load(project is null ? null : LoadFilters?.Invoke(project.Project.Id));
        _pendingExternalRefresh = false;
        Changed?.Invoke();
    }

    /// <summary>Updates navigation args for the same project without clearing board, selection, or filters.</summary>
    public void SyncProjectContext(ProjectNavigationArgs args)
    {
        if (Project?.Project.Id != args.Project.Id)
        {
            SetProject(args);
            return;
        }

        Project = args;
        Changed?.Invoke();
    }

    public void ClearBoardScope()
    {
        if (!Filters.ScopeIsActive)
        {
            return;
        }

        Filters.ClearScope();
        FiltersChanged();
    }

    /// <summary>Clear every filter (type, priority, hide done, due soon, module, labels).</summary>
    public void ClearFilters()
    {
        if (!Filters.IsActive)
        {
            return;
        }

        Filters.Clear();
        FiltersChanged();
    }

    /// <summary>Change one filter through <paramref name="change"/>, then tell the board and toolbar.</summary>
    public void ChangeFilters(Action<BoardFilters> change)
    {
        change(Filters);
        FiltersChanged();
    }

    /// <summary>Drop filters on deleted labels/modules; raises only when something was removed.</summary>
    public void PruneFilters(ISet<string> labelIds, ISet<string> moduleIds)
    {
        if (Filters.Prune(labelIds, moduleIds))
        {
            FiltersChanged();
        }
    }

    public void SetBoard(BoardSnapshot board)
    {
        Board = board;
        DataVersion = board.DataVersion;
        _pendingExternalRefresh = false;
        // The selection is the board's current copy, so an editor sees what the write changed; gone when the task is.
        if (SelectedTask is not null)
        {
            SelectedTask = board.Tasks.FirstOrDefault(task => task.Id == SelectedTask.Id);
        }

        BoardUpdated?.Invoke(board);
        Changed?.Invoke();
    }

    /// <summary>Apply a board snapshot from another writer (CLI, second instance) without clearing selection.</summary>
    public bool TryApplyExternalBoard(BoardSnapshot board)
    {
        if (board.DataVersion == DataVersion)
        {
            return false;
        }

        if (ShouldDeferExternalRefresh())
        {
            _pendingExternalRefresh = true;
            DataVersion = board.DataVersion;
            Board = board;
            return false;
        }

        ApplyExternalBoardNow(board);
        return true;
    }

    public void FlushPendingExternalBoard()
    {
        if (!_pendingExternalRefresh || Board is null || ShouldDeferExternalRefresh())
        {
            return;
        }

        _pendingExternalRefresh = false;
        var board = Board;
        ApplyExternalBoardNow(board);
    }

    private void ApplyExternalBoardNow(BoardSnapshot board)
    {
        Board = board;
        DataVersion = board.DataVersion;
        if (SelectedTask is not null)
        {
            var refreshed = board.Tasks.FirstOrDefault(task => task.Id == SelectedTask.Id);
            SelectedTask = refreshed;
        }

        BoardUpdated?.Invoke(board);
        Changed?.Invoke();
    }

    public void SelectTask(TaskSummary? task)
    {
        SelectedTask = task;
        Changed?.Invoke();
    }

    public void SetBoardListView(bool listView)
    {
        if (BoardListView == listView)
        {
            return;
        }

        BoardListView = listView;
        BoardDisplayChanged?.Invoke();
    }

    public void SetBoardScope(string? moduleId, string? labelId)
    {
        Filters.ModuleId = moduleId;
        Filters.LabelIds.Clear();
        if (labelId is not null)
        {
            LabelFilterIds.Add(labelId);
        }

        FiltersChanged();
    }

    public void ToggleLabelScope(string labelId)
    {
        Filters.ModuleId = null;
        BoardFilters.Toggle(Filters.LabelIds, labelId);

        FiltersChanged();
    }
}