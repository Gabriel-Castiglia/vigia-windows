// Vigia -- a question with named buttons ("Reload" / "Keep my changes").
// Copyright (C) 2026 Gabriel Castiglia. Licensed under the GNU GPL, version 2 only.
// Date: November 13, 2026
// SPDX-License-Identifier: GPL-2.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Vigia;

/// <summary>Rounded dialog in the style of InputDialog. The first line of the text is the heading, the rest
/// the explanation. Buttons are laid out right to left from the last one, which is the default (Enter);
/// Escape gives <c>cancel</c>, the index of a button or -1 for none of them. Ask returns the index of the button
/// chosen.</summary>
public sealed class ChoiceDialog : Window
{
    private int _choice;
    private CheckBox? _check;

    private ChoiceDialog(Window owner, string text, string[] buttons, int cancel, string? checkLabel = null)
    {
        DialogFrame.Setup(this, owner);
        _choice = cancel;
        ShowActivated = owner.ShowActivated;   // the self-test's window, out of sight, never takes the focus
        // Escape presses the cancel button; without one, it closes the question
        if (cancel < 0) KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };

        var lines = text.Split('\n', 2);
        Title = lines[0];   // the window has no title bar; this is the name Narrator reads for it
        var stack = new StackPanel { Width = 400 };
        var head = new TextBlock
        {
            Text = lines[0], FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, lines.Length > 1 ? 8 : 14), FontFamily = (FontFamily)FindResource("Gm.Font"),
        };
        head.SetResourceReference(TextBlock.ForegroundProperty, "Gm.Text");
        stack.Children.Add(head);
        if (lines.Length > 1)
        {
            var body = new TextBlock { Text = lines[1], FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16), FontFamily = (FontFamily)FindResource("Gm.Font") };
            body.SetResourceReference(TextBlock.ForegroundProperty, "Gm.TextMuted");
            stack.Children.Add(body);
        }
        if (checkLabel != null)   // a box under the text, such as "Don't ask again in this window"
        {
            _check = new CheckBox { Content = checkLabel, FontSize = 13, Margin = new Thickness(0, 0, 0, 16), FontFamily = (FontFamily)FindResource("Gm.Font") };
            _check.SetResourceReference(Control.ForegroundProperty, "Gm.Text");
            stack.Children.Add(_check);
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < buttons.Length; i++)
        {
            int n = i;
            var b = new Button { Content = buttons[i], Style = (Style)FindResource("Gm.DialogButton"), IsDefault = i == buttons.Length - 1, IsCancel = i == cancel };
            b.Click += (_, _) => { _choice = n; DialogResult = true; };
            row.Children.Add(b);
        }
        stack.Children.Add(row);

        var card = DialogFrame.Card(this, stack, new Thickness(22, 20, 22, 18));
        Content = card;
    }

    /// <summary>--render-chrome: the dialog built but not shown.</summary>
    internal static Window ForTest(Window owner, string text, string[] buttons, int cancel, string? checkLabel = null) =>
        new ChoiceDialog(owner, text, buttons, cancel, checkLabel);

    /// <summary>--self-test: the question answered with that button.</summary>
    internal void ChooseForTest(int button) { _choice = button; DialogResult = true; }

    /// <summary>Shows the question and returns the index of the button chosen (cancel on Escape or close).</summary>
    public static int Ask(Window owner, string text, string[] buttons, int cancel)
    {
        var d = new ChoiceDialog(owner, text, buttons, cancel);
        d.ShowDialog();
        return d._choice;
    }

    /// <summary>The same with a check box under the text; <paramref name="isChecked"/> says whether it was ticked
    /// (only when a button other than cancel was chosen).</summary>
    public static int Ask(Window owner, string text, string[] buttons, int cancel, string checkLabel, out bool isChecked)
    {
        var d = new ChoiceDialog(owner, text, buttons, cancel, checkLabel);
        d.ShowDialog();
        isChecked = d._choice != cancel && d._check?.IsChecked == true;
        return d._choice;
    }
}
