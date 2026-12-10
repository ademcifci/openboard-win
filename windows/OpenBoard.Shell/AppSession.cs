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
    public string BoardFilter { get; private set; } = "all";
    public string? ModuleFilterId { get; private set; }
    public HashSet<string> LabelFilterIds { get; } = [];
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

    public void SetProject(ProjectNavigationArgs? project)
    {
        Project = project;
        Board = null;
        SelectedTask = null;
        DataVersion = -1;
        ModuleFilterId = null;
        LabelFilterIds.Clear();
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
        if (ModuleFilterId is null && LabelFilterIds.Count == 0)
        {
            return;
        }

        ModuleFilterId = null;
        LabelFilterIds.Clear();
        BoardDisplayChanged?.Invoke();
    }

    public void SetBoard(BoardSnapshot board)
    {
        Board = board;
        DataVersion = board.DataVersion;
        _pendingExternalRefresh = false;
        if (SelectedTask is not null
            && board.Tasks.All(task => task.Id != SelectedTask.Id))
        {
            SelectedTask = null;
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

    public void SetBoardDisplay(bool listView, string filter)
    {
        var filterChanged = BoardFilter != filter;
        if (BoardListView == listView && !filterChanged)
        {
            return;
        }

        BoardListView = listView;
        BoardFilter = filter;
        if (filterChanged)
        {
            ModuleFilterId = null;
            LabelFilterIds.Clear();
        }

        BoardDisplayChanged?.Invoke();
    }

    public void SetBoardScope(string? moduleId, string? labelId)
    {
        ModuleFilterId = moduleId;
        LabelFilterIds.Clear();
        if (labelId is not null)
        {
            LabelFilterIds.Add(labelId);
        }

        BoardDisplayChanged?.Invoke();
    }

    public void ToggleLabelScope(string labelId)
    {
        ModuleFilterId = null;
        if (!LabelFilterIds.Add(labelId))
        {
            LabelFilterIds.Remove(labelId);
        }

        BoardDisplayChanged?.Invoke();
    }
}