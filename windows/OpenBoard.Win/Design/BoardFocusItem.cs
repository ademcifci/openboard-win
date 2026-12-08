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
        FocusVisualMargin = new Thickness(-4); // ITEM tier: one accent ring with a 2px gap, see ControlStyles.xaml
        FocusVisualSecondaryThickness = new Thickness(0);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Padding = new Thickness(0);
    }

    /// <summary>True while this item itself has keyboard focus: the card hides its selected stroke so only the focus ring shows.</summary>
    public bool KeyboardFocused { get; private set; }

    /// <summary>Restyles the card when <see cref="KeyboardFocused"/> changes.</summary>
    public Action? Restyle { get; set; }

    protected override void OnGotFocus(RoutedEventArgs e)
    {
        base.OnGotFocus(e);
        if (ReferenceEquals(e.OriginalSource, this)) Set(FocusState == FocusState.Keyboard);
    }

    protected override void OnLostFocus(RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        if (ReferenceEquals(e.OriginalSource, this)) Set(false);
    }

    private void Set(bool value)
    {
        if (KeyboardFocused == value) return;
        KeyboardFocused = value;
        Restyle?.Invoke();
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
