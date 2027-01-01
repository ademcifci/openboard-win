using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace OpenBoard_Win;

/// <summary>Enter and Escape belong to the input method while it is composing text.</summary>
internal static class Ime
{
    /// <summary>True while <paramref name="box"/> holds uncommitted composition. Call once, when the box is built.</summary>
    internal static Func<bool> Track(TextBox box)
    {
        var composing = false;
        box.TextCompositionStarted += (_, _) => composing = true;
        box.TextCompositionEnded += (_, _) => composing = false;
        box.LostFocus += (_, _) => composing = false; // leaving the box ends it, whether or not the box says so
        return () => composing;
    }

    /// <summary>KeyDown that does not see Enter or Escape during composition (nor does the dialog around the box).</summary>
    internal static void OnKeyDown(TextBox box, KeyEventHandler handler)
    {
        var composing = Track(box);
        box.KeyDown += (sender, e) =>
        {
            if (composing() && e.Key is VirtualKey.Enter or VirtualKey.Escape) e.Handled = true;
            else handler(sender, e);
        };
    }
}
