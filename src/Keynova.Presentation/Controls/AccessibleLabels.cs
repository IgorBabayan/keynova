using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Keynova.Presentation.Controls;

/// <summary>
/// Gives every input in a settings-style window an accessible name, so a screen reader says "Start hidden, toggle
/// switch, off" rather than just "toggle switch". Settings rows are a label column (title and detail text) next to
/// their controls; a control without its own name is labelled by its row's title and described by the detail.
/// Icon-only buttons fall back to their tooltip, text boxes to their placeholder.
/// </summary>
public static class AccessibleLabels
{
    /// <summary>Labels the window once it opens, and list rows as they're created.</summary>
    public static void Attach(Window window)
    {
        window.Opened += (_, _) =>
        {
            Apply(window);
            foreach (var list in window.GetVisualDescendants().OfType<ItemsControl>())
            {
                list.ContainerPrepared += (_, e) => Dispatcher.UIThread.Post(() => Apply(e.Container), DispatcherPriority.Background);
            }
        };
    }

    public static void Apply(Visual root)
    {
        if (root is Control control)
        {
            Label(control);
        }

        foreach (var descendant in root.GetVisualDescendants().OfType<Control>())
        {
            Label(descendant);
        }
    }

    /// <summary>The name a screen reader reads for <paramref name="control"/>, as Avalonia's automation peer reports it.</summary>
    public static string? NameOf(Control control) =>
        Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(control).GetName();

    public static bool IsInput(Control control) =>
        control is Button or ComboBox or Slider or TextBox or ListBox or NumericUpDown;

    private static void Label(Control control)
    {
        if (!IsInput(control)
            || !string.IsNullOrWhiteSpace(AutomationProperties.GetName(control))
            || AutomationProperties.GetLabeledBy(control) is not null)
        {
            return;
        }

        if (control is ContentControl { Content: string text } && !string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (RowLabel(control) is var (title, detail) && title is not null)
        {
            AutomationProperties.SetLabeledBy(control, title);
            if (detail is not null && string.IsNullOrEmpty(AutomationProperties.GetHelpText(control)))
            {
                control.Bind(AutomationProperties.HelpTextProperty, detail.GetObservable(TextBlock.TextProperty));
            }

            return;
        }

        if (ToolTip.GetTip(control) is string tip && !string.IsNullOrWhiteSpace(tip))
        {
            AutomationProperties.SetName(control, tip);
        }
        else if (control is TextBox { PlaceholderText: { Length: > 0 } placeholder })
        {
            AutomationProperties.SetName(control, placeholder.TrimEnd('…', '.'));
        }
    }

    /// <summary>The title and detail text of the settings row (a Grid with class "setting") holding the control.</summary>
    private static (TextBlock? Title, TextBlock? Detail)? RowLabel(Control control)
    {
        Visual? current = control;
        for (var depth = 0; depth < 4 && current is not null; depth++)
        {
            current = current.GetVisualParent();
            if (current is Grid row && row.Classes.Contains("setting"))
            {
                var label = row.Children.OfType<StackPanel>().FirstOrDefault(p => p.Classes.Contains("label"));
                if (label is null)
                {
                    return null;
                }

                var texts = label.Children.OfType<TextBlock>().ToArray();
                return (texts.FirstOrDefault(t => !t.Classes.Contains("detail")),
                        texts.FirstOrDefault(t => t.Classes.Contains("detail") && !t.Classes.Contains("error")));
            }
        }

        return null;
    }
}
