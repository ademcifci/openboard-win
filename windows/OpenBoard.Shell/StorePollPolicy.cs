namespace OpenBoard.Shell;

public static class StorePollPolicy
{
    public static bool ShouldPoll(
        bool windowVisible,
        bool hasActiveProject,
        bool storePathSet,
        bool deferExternalRefresh,
        bool pollBusy) =>
        windowVisible
        && hasActiveProject
        && storePathSet
        && !deferExternalRefresh
        && !pollBusy;
}