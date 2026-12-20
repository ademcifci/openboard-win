using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using Windows.System;
using Windows.UI;

namespace OpenBoard_Win;

public sealed partial class MainWindow
{
    private void AddShellAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accel = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accel.Invoked += (_, args) =>
        {
            args.Handled = true; // else one F11 press toggled full screen twice
            action();
        };
        RootGrid.KeyboardAccelerators.Add(accel);
    }

    // Plain-key shortcuts must not fire while the user types in a field.
    private bool IsTyping() =>
        FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox or RichEditBox or PasswordBox or AutoSuggestBox;

    // The keyboard-focused card wins over the selected task: arrowing between cards does not select.
    internal TaskSummary? CommandTarget() =>
        TryGetBoardPage(out var b) && b.KeyboardFocusedTask is { } t ? t : Session.SelectedTask;

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        static bool Down(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var ctrl = Down(VirtualKey.Control);
        var alt = Down(VirtualKey.Menu);
        var shift = Down(VirtualKey.Shift);
        var rightAlt = Down(VirtualKey.RightMenu);

        switch (ShellKeys.Route((int)e.Key, ctrl, alt, shift, rightAlt, IsTyping(), ShellDialogs.IsDialogOpen,
                    CommandTarget() is not null && TryGetBoardPage(out _)))
        {
            case ShellKeyAction.NextProject:
                e.Handled = true;
                CycleProject(1);
                break;
            case ShellKeyAction.PreviousProject:
                e.Handled = true;
                CycleProject(-1);
                break;
            case ShellKeyAction.ReleaseTask:
                // Only a held task: on any other the key stays unhandled.
                if (CommandTarget() is { HeldByAgent: true } held)
                {
                    e.Handled = true;
                    _ = ReleaseTaskAsync(held);
                }

                break;
            case ShellKeyAction.NextLane:
                e.Handled = true;
                NudgeSelectedTaskLaneFromKeyboard(1);
                break;
            case ShellKeyAction.PreviousLane:
                e.Handled = true;
                NudgeSelectedTaskLaneFromKeyboard(-1);
                break;
        }
    }

    private void OnSidebarPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var props = e.GetCurrentPoint(SidebarHost).Properties;
        var action = ShellKeys.RouteXButton(props.IsXButton1Pressed, props.IsXButton2Pressed, ShellDialogs.IsDialogOpen);
        if (action == ShellKeyAction.None) return;
        e.Handled = true;
        CycleProject(action == ShellKeyAction.NextProject ? 1 : -1);
    }
}
