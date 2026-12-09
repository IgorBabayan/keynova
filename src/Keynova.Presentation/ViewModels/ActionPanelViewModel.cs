using CommunityToolkit.Mvvm.ComponentModel;
using Keynova.Application.Actions;
using Keynova.Application.Search;
using Keynova.Domain.Input;

namespace Keynova.Presentation.ViewModels;

/// <summary>The searchable contextual action list (Ctrl/Cmd + K).</summary>
public sealed partial class ActionPanelViewModel : ObservableObject
{
    private IReadOnlyList<ResultAction> _actions = [];

    public ActionPanelViewModel()
    {
        Filter = string.Empty;
        Title = string.Empty;
        Rows = [];
    }

    [ObservableProperty]
    public partial string Filter { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ActionRow> Rows { get; private set; }

    [ObservableProperty]
    public partial int SelectedIndex { get; private set; }

    public ResultAction? SelectedAction => SelectedIndex >= 0 && SelectedIndex < Rows.Count ? Rows[SelectedIndex].Action : null;

    public void Load(string title, IReadOnlyList<ResultAction> actions)
    {
        _actions = actions;
        Title = title;
        if (Filter.Length == 0)
        {
            Apply();
        }
        else
        {
            Filter = string.Empty;
        }
    }

    public void Move(int delta)
    {
        if (Rows.Count == 0)
        {
            return;
        }

        Select(Math.Clamp(SelectedIndex + delta, 0, Rows.Count - 1));
    }

    public void Select(int index)
    {
        if (SelectedIndex >= 0 && SelectedIndex < Rows.Count)
        {
            Rows[SelectedIndex].IsSelected = false;
        }

        SelectedIndex = index;
        if (index >= 0 && index < Rows.Count)
        {
            Rows[index].IsSelected = true;
        }
    }

    partial void OnFilterChanged(string value) => Apply();

    private void Apply()
    {
        var platform = Shortcut.CurrentPlatform;
        IEnumerable<(ResultAction Action, int[] Highlights, int Score)> matches;
        if (string.IsNullOrWhiteSpace(Filter))
        {
            matches = _actions.Select(a => (a, Array.Empty<int>(), 0));
        }
        else
        {
            matches = _actions
                .Select(a => (Action: a, Match: FuzzyMatcher.Match(Filter.Trim(), a.Title)))
                .Where(m => m.Match.Result.IsMatch)
                .OrderByDescending(m => m.Match.Result.Score)
                .Select(m => (m.Action, m.Match.Positions, m.Match.Result.Score));
        }

        Rows = matches
            .Select(m => new ActionRow(m.Action, m.Highlights, KeyCaps.From(m.Action.Shortcut?.ToDisplayParts(platform) ?? [])))
            .ToArray();
        SelectedIndex = -1;
        Select(Rows.Count > 0 ? 0 : -1);
    }
}
