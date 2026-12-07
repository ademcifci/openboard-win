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
}
