using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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

    /// <summary>Selected card, set by the board's card styling; exposed through the UIA SelectionItem pattern.</summary>
    public bool IsSelectedItem
    {
        get => _isSelectedItem;
        set
        {
            if (_isSelectedItem == value) return;
            _isSelectedItem = value;
            if (IsCard && AutomationPeer.ListenerExists(AutomationEvents.PropertyChanged)
                && FrameworkElementAutomationPeer.FromElement(this) is BoardFocusItemPeer peer)
                peer.RaisePropertyChangedEvent(Microsoft.UI.Xaml.Automation.SelectionItemPatternIdentifiers.IsSelectedProperty, !value, value);
        }
    }

    private bool _isSelectedItem;

    /// <summary>A collapsed Done lane: one stop that expands the lane when invoked.</summary>
    public bool IsRail { get; set; }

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

    /// <summary>True while this item itself has keyboard or programmatic focus (not pointer): the card hides its selected stroke so only the focus ring shows.</summary>
    public bool KeyboardFocused { get; private set; }

    /// <summary>Restyles the card when <see cref="KeyboardFocused"/> changes.</summary>
    public Action? Restyle { get; set; }

    protected override void OnGotFocus(RoutedEventArgs e)
    {
        base.OnGotFocus(e);
        if (ReferenceEquals(e.OriginalSource, this)) Set(FocusState is FocusState.Keyboard or FocusState.Programmatic); // WinUI draws the ring for programmatic focus after keyboard input too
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

    private sealed partial class BoardFocusItemPeer(BoardFocusItem owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider, ISelectionItemProvider, IExpandCollapseProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() =>
            owner.IsCard ? AutomationControlType.ListItem : owner.IsRail ? AutomationControlType.Button : AutomationControlType.Group;

        protected override object? GetPatternCore(PatternInterface pattern) =>
            (pattern is PatternInterface.Invoke or PatternInterface.SelectionItem && owner.IsCard)
            || (pattern is PatternInterface.Invoke or PatternInterface.ExpandCollapse && owner.IsRail)
                ? this
                : base.GetPatternCore(pattern);

        public ExpandCollapseState ExpandCollapseState => ExpandCollapseState.Collapsed;

        public void Expand() => Invoke();

        public void Collapse() { }

        public bool IsSelected => owner.IsSelectedItem;

        public IRawElementProviderSimple? SelectionContainer => null;

        // Selection is single: adding acts as Select; removing is refused, as a single-select list does.
        public void Select() => Invoke();

        public void AddToSelection() => Invoke();

        public void RemoveFromSelection() => throw new InvalidOperationException("Selection is single; select another card instead.");

        public void Invoke()
        {
            if (owner.DispatcherQueue.HasThreadAccess) owner.InvokeAction?.Invoke();
            else owner.DispatcherQueue.TryEnqueue(() => owner.InvokeAction?.Invoke());
        }

        protected override string GetClassNameCore() => owner.IsCard ? "BoardCard" : "BoardLane";
    }
}
