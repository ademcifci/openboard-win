using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

/// <summary>What the dialog knows about one setting while it draws it.</summary>
internal sealed record ConnectorFieldContext(
    ConnectorInfo Connector,
    ConnectorField Field,
    /// <summary>The saved value: the connector's own, or the project's in Project Settings.</summary>
    ConnectorValue? Value,
    /// <summary>In Project Settings: the project's lane, label or module names for those kinds; null for a typed name.</summary>
    IReadOnlyList<string>? Names,
    /// <summary>A refusal from the core, or what Validate or the last run said about this setting.</summary>
    string? Error,
    IReadOnlyList<ProjectSummary> Projects,
    /// <summary>The choices an options_from menu loaded, or null before they were asked for.</summary>
    IReadOnlyList<ConnectorOption>? Loaded,
    bool Loading,
    string? LoadError,
    bool ReplacingSecret,
    /// <summary>Saves the value (null clears it); the dialog shows a refusal under the field and redraws.</summary>
    Func<string?, Task> Save,
    Func<Task> LoadOptions,
    Action<bool> SetReplacing);

/// <summary>Draws one connector setting as the control its type asks for, like the Mac app's ConnectorFieldRow.</summary>
internal static class ConnectorFields
{
    public static UIElement Build(ConnectorFieldContext c)
    {
        var field = c.Field;
        var value = c.Value;
        var tag = $"{c.Connector.Id}:f:{field.Key}";
        var panel = new StackPanel { Spacing = 4 };
        UIElement? control = field.Kind switch
        {
            "secret" => Secret(c, value, tag),
            "toggle" => Toggle(c, value, tag),
            "choice" => Choice(c, value, tag),
            "project" => Project(c, value, tag),
            "list" => Typed(c, tag, ConnectorForm.ListOf(field, value), ConnectorForm.JsonList, multiline: true, field.Placeholder.Length > 0 ? field.Placeholder : "One per line"),
            "number" => Typed(c, tag, ConnectorForm.TextOf(field, value), ConnectorForm.JsonNumber),
            "folder" or "file" => PathField(c, value, tag),
            "mapping" => Mapping(c, value, tag),
            "lane" or "label" or "module" when c.Names is not null =>
                DialogChrome.EnsureLabeled(Combo(c, tag, c.Names.Select(n => (n, n)), ConnectorForm.TextOf(field, value), withNone: true)),
            _ => Typed(c, tag, ConnectorForm.TextOf(field, value), ConnectorForm.JsonText), // text, url, duration, and lane, label, module (typed: project-level ones are a later update)
        };
        panel.Children.Add(control);
        if (!string.IsNullOrEmpty(c.Error)) panel.Children.Add(DialogChrome.Hint($"Problem: {c.Error}"));
        else if (field.Help.Length > 0) panel.Children.Add(DialogChrome.Hint(field.Help));
        if (field.Link.Length > 0 && Uri.TryCreate(field.Link, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps)
            panel.Children.Add(new HyperlinkButton { Content = $"Where to find {field.Label}", NavigateUri = link, Padding = new Thickness(0) });
        return panel;
    }

    private static string Prompt(ConnectorField f) => f.Placeholder.Length > 0 ? f.Placeholder : f.Required ? "Required" : "Optional";

    private static TextBox Box(ConnectorFieldContext c, string tag, string text, string placeholder, bool multiline = false)
    {
        var box = new TextBox { Header = c.Field.Label, Text = text, PlaceholderText = placeholder, Tag = tag, AcceptsReturn = multiline };
        if (multiline) { box.MinHeight = 72; box.TextWrapping = TextWrapping.Wrap; }
        DialogChrome.StyleField(box);
        return box;
    }

    /// <summary>Text that saves on Enter (not for several lines) or when it loses focus, only when it changed.</summary>
    private static UIElement Typed(ConnectorFieldContext c, string tag, string text, Func<string, string?> toJson, bool multiline = false, string? placeholder = null)
    {
        var box = Box(c, tag, text, placeholder ?? Prompt(c.Field), multiline);
        var saved = text;
        async Task Commit()
        {
            if (box.Text == saved) return;
            saved = box.Text;
            await c.Save(toJson(box.Text));
        }

        box.LostFocus += async (_, _) => await Commit();
        if (!multiline)
            Ime.OnKeyDown(box, async (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await Commit(); }
            });
        return DialogChrome.EnsureLabeled(box);
    }

    /// <summary>A secret is never shown again: "Saved" with Replace and Remove, or a box for a new one.</summary>
    private static UIElement Secret(ConnectorFieldContext c, ConnectorValue? value, string tag)
    {
        var saved = value?.SecretSaved ?? false;
        var row = new StackPanel { Spacing = 8 };
        if (saved && !c.ReplacingSecret)
        {
            row.Children.Add(new TextBlock { Text = $"{c.Field.Label}: saved", TextWrapping = TextWrapping.Wrap });
            var replace = new Button { Content = "Replace", Tag = tag };
            AutomationProperties.SetName(replace, $"Replace {c.Field.Label}");
            replace.Click += (_, _) => c.SetReplacing(true);
            var remove = new Button { Content = "Remove" };
            AutomationProperties.SetName(remove, $"Remove {c.Field.Label}");
            remove.Click += async (_, _) => await c.Save(null);
            row.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { replace, remove } });
            return row;
        }

        var box = new PasswordBox { Header = c.Field.Label, PlaceholderText = saved ? "New value" : "Not saved", Tag = tag };
        var save = new Button { Content = "Save" };
        AutomationProperties.SetName(save, $"Save {c.Field.Label}");
        async Task Commit()
        {
            if (box.Password.Length == 0) return;
            c.SetReplacing(false);
            await c.Save(System.Text.Json.JsonSerializer.Serialize(box.Password));
        }

        save.Click += async (_, _) => await Commit();
        box.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await Commit(); }
        };
        row.Children.Add(DialogChrome.EnsureLabeled(box));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { save } };
        if (saved)
        {
            var cancel = new Button { Content = "Cancel" };
            AutomationProperties.SetName(cancel, $"Cancel replacing {c.Field.Label}");
            cancel.Click += (_, _) => c.SetReplacing(false);
            buttons.Children.Add(cancel);
        }

        row.Children.Add(buttons);
        return row;
    }

    private static UIElement Toggle(ConnectorFieldContext c, ConnectorValue? value, string tag)
    {
        var toggle = new ToggleSwitch { Header = c.Field.Label, IsOn = ConnectorForm.BoolOf(c.Field, value), Tag = tag };
        var shown = toggle.IsOn;
        toggle.Toggled += async (_, _) =>
        {
            if (toggle.IsOn == shown) return;
            shown = toggle.IsOn;
            await c.Save(ConnectorForm.JsonBool(toggle.IsOn));
        };
        return toggle;
    }

    private static ComboBox Combo(ConnectorFieldContext c, string tag, IEnumerable<(string Value, string Label)> items, string selected, bool withNone)
    {
        var combo = new ComboBox { Header = c.Field.Label, Tag = tag, MinWidth = 220 };
        var list = new List<(string Value, string Label)>();
        if (withNone) list.Add(("", "None"));
        list.AddRange(items);
        if (selected.Length > 0 && list.All(i => i.Value != selected)) list.Insert(withNone ? 1 : 0, (selected, selected));
        foreach (var (v, label) in list) combo.Items.Add(new ComboBoxItem { Content = label, Tag = v });
        combo.SelectedIndex = Math.Max(0, list.FindIndex(i => i.Value == selected));
        DialogChrome.StyleCombo(combo);
        var shown = combo.SelectedIndex;
        combo.SelectionChanged += async (_, _) =>
        {
            if (combo.SelectedIndex == shown || combo.SelectedItem is not ComboBoxItem { Tag: string v }) return;
            shown = combo.SelectedIndex;
            await c.Save(ConnectorForm.JsonText(v));
        };
        return combo;
    }

    private static UIElement Choice(ConnectorFieldContext c, ConnectorValue? value, string tag)
    {
        var selected = ConnectorForm.TextOf(c.Field, value);
        var withNone = !c.Field.Required || selected.Length == 0;
        if (c.Field.OptionsFrom.Length == 0)
            return DialogChrome.EnsureLabeled(Combo(c, tag, c.Field.Options.Select(o => (o, o)), selected, withNone));

        // The choices come from the program, so they load when asked.
        var combo = Combo(c, tag, (c.Loaded ?? []).Select(o => (o.Value, o.Label)), selected, withNone);
        var load = new Button { Content = c.Loading ? "Loading…" : c.Loaded is null ? "Load choices" : "Reload choices", IsEnabled = !c.Loading };
        AutomationProperties.SetName(load, $"{load.Content} for {c.Field.Label}");
        load.Click += async (_, _) => await c.LoadOptions();
        var row = new StackPanel { Spacing = 8, Children = { DialogChrome.EnsureLabeled(combo), load } };
        if (c.LoadError is { Length: > 0 } error) row.Children.Add(DialogChrome.Hint($"Problem: {error}"));
        return row;
    }

    private static UIElement Project(ConnectorFieldContext c, ConnectorValue? value, string tag) =>
        DialogChrome.EnsureLabeled(Combo(c, tag, c.Projects.Where(p => !p.Archived).Select(p => (p.Key, p.Name)), ConnectorForm.TextOf(c.Field, value), withNone: true));

    private static UIElement PathField(ConnectorFieldContext c, ConnectorValue? value, string tag)
    {
        var folder = c.Field.Kind == "folder";
        var current = ConnectorForm.TextOf(c.Field, value);
        var box = Typed(c, tag, current, ConnectorForm.JsonText, placeholder: folder ? @"C:\path\to\folder" : @"C:\path\to\file");
        var choose = new Button { Content = "Choose…" };
        AutomationProperties.SetName(choose, $"Choose {c.Field.Label}");
        choose.Click += async (_, _) =>
        {
            var path = await Pick(folder);
            if (path is not null) await c.Save(ConnectorForm.JsonText(path));
        };
        return new StackPanel { Spacing = 8, Children = { box, choose } };
    }

    /// <summary>A folder, or a file of any type, from the system picker; null when cancelled.</summary>
    internal static async Task<string?> Pick(bool folder)
    {
        if (App.MainWindowInstance is not { } window) return null;
        var handle = WindowHandle.Get(window);
        if (folder)
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
            return (await picker.PickSingleFolderAsync())?.Path;
        }
        else
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
            return (await picker.PickSingleFileAsync())?.Path;
        }
    }

    /// <summary>A table from outside values to OpenBoard ones, like OpenProject statuses to lanes.</summary>
    private static UIElement Mapping(ConnectorFieldContext c, ConnectorValue? value, string tag)
    {
        var map = ConnectorForm.MappingOf(c.Field, value);
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = c.Field.Label, TextWrapping = TextWrapping.Wrap });
        foreach (var (key, to) in map)
        {
            var remove = new Button { Content = "Remove" };
            AutomationProperties.SetName(remove, $"Remove {key} to {to}");
            var rest = new Dictionary<string, string>(map);
            rest.Remove(key);
            remove.Click += async (_, _) => await c.Save(ConnectorForm.JsonMapping(rest));
            panel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new TextBlock { Text = $"{key} → {to}", VerticalAlignment = VerticalAlignment.Center }, remove },
            });
        }

        var from = new TextBox { Header = "From", Tag = tag };
        var toBox = new TextBox { Header = "To" };
        DialogChrome.StyleField(from);
        DialogChrome.StyleField(toBox);
        var add = new Button { Content = "Add", VerticalAlignment = VerticalAlignment.Bottom };
        AutomationProperties.SetName(add, $"Add to {c.Field.Label}");
        async Task Commit()
        {
            if (from.Text.Trim().Length == 0 || toBox.Text.Trim().Length == 0) return;
            await c.Save(ConnectorForm.JsonMapping(new Dictionary<string, string>(map) { [from.Text.Trim()] = toBox.Text.Trim() }));
        }

        add.Click += async (_, _) => await Commit();
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { DialogChrome.EnsureLabeled(from), DialogChrome.EnsureLabeled(toBox), add },
        });
        return panel;
    }
}
