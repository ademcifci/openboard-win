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
        accel.Invoked += (_, _) =>
        {
            action();
            return;
        };
        RootGrid.KeyboardAccelerators.Add(accel);
    }

    // Plain-key shortcuts must not fire while the user types in a field.
    private bool IsTyping() =>
        FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox or RichEditBox or PasswordBox or AutoSuggestBox;

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (ShellDialogs.IsDialogOpen || Session.SelectedTask is null || !TryGetBoardPage(out _))
        {
            return;
        }

        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (!ctrl)
        {
            return;
        }

        switch (e.Key)
        {
            case (VirtualKey)0xDD:
                e.Handled = true;
                NudgeSelectedTaskLaneFromKeyboard(1);
                break;
            case (VirtualKey)0xDB:
                e.Handled = true;
                NudgeSelectedTaskLaneFromKeyboard(-1);
                break;
        }
    }
}
