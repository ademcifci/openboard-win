namespace OpenBoard_Win;

public sealed class ModuleListRow(string id, string name, string summary, string description, bool pinned, double progress = 0, bool archived = false)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Summary { get; } = summary;
    public string Description { get; } = description;
    public bool Pinned { get; } = pinned;
    public double Progress { get; } = progress;
    public bool Archived { get; } = archived;
    public string ArchiveLabel => Archived ? "Unarchive" : "Archive";
    public string ActionsName => $"Actions for {Name}";
    public Microsoft.UI.Xaml.Visibility PinVisibility => Archived ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
    public string PinLabel => Pinned ? "Unpin" : "Pin";
}