using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace OpenBoard_Win.Design;

/// <summary>Focusable wrapper around a board card or lane header: gives keyboard navigation and screen readers one named stop.</summary>
public sealed partial class BoardFocusItem : ContentControl
{
    public string? LaneId { get; set; }

    /// <summary>Null for a lane header.</summary>
    public string? TaskId { get; set; }

    /// <summary>The inner "Task actions" / "Lane actions" button.</summary>
    public Control? Inner { get; set; }

    /// <summary>Run by the UIA Invoke pattern (screen-reader "activate") on a card.</summary>
    public Action? InvokeAction { get; set; }

    public bool IsCard => TaskId != null;

    public BoardFocusItem()
    {
        IsTabStop = false;
        UseSystemFocusVisuals = true;
        FocusVisualMargin = new Thickness(-3); // ITEM tier: 1px gap, see ControlStyles.xaml
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Padding = new Thickness(0);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new BoardFocusItemPeer(this);

    private sealed partial class BoardFocusItemPeer(BoardFocusItem owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() =>
            owner.IsCard ? AutomationControlType.ListItem : AutomationControlType.Group;

        protected override object? GetPatternCore(PatternInterface pattern) =>
            pattern == PatternInterface.Invoke && owner.IsCard ? this : base.GetPatternCore(pattern);

        public void Invoke()
        {
            if (owner.DispatcherQueue.HasThreadAccess) owner.InvokeAction?.Invoke();
            else owner.DispatcherQueue.TryEnqueue(() => owner.InvokeAction?.Invoke());
        }

        protected override string GetClassNameCore() => owner.IsCard ? "BoardCard" : "BoardLane";
    }
}
