using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Keynova.Extensions.Abstractions;

namespace Keynova.Presentation.ViewModels;

/// <summary>A command's detail page in the launcher: title, text, metadata; its actions are in the action panel.</summary>
public sealed partial class DetailViewModel : ObservableObject
{
    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    /// <summary>The text is still arriving (an AI answer).</summary>
    [ObservableProperty]
    public partial bool IsStreaming { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasText))]
    public partial string Text { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool Monospace { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMetadata))]
    public partial IReadOnlyList<DetailMetadata> Metadata { get; private set; } = [];

    public IReadOnlyList<ItemAction> Actions { get; private set; } = [];

    public bool HasError => Error is not null;

    public bool HasText => Text.Length > 0;

    public bool HasMetadata => Metadata.Count > 0;

    public void BeginLoading(string title)
    {
        Show(new DetailView { Title = title });
        IsLoading = true;
    }

    public void Show(DetailView view)
    {
        Title = view.Title;
        Text = view.Text;
        Monospace = view.Monospace;
        Metadata = view.Metadata;
        Actions = view.Actions;
        Error = null;
        IsLoading = false;
        IsOpen = true;
    }

    public void Fail(string message)
    {
        Error = message;
        IsLoading = false;
    }

    /// <summary>Opens an empty page whose text arrives through <see cref="UpdateStream"/>; <paramref name="stop"/> is its only action meanwhile.</summary>
    public void BeginStream(string title, IReadOnlyList<DetailMetadata> metadata, ItemAction stop)
    {
        Show(new DetailView { Title = title, Metadata = metadata, Actions = [stop] });
        IsStreaming = true;
    }

    public void UpdateStream(string text)
    {
        if (IsOpen && IsStreaming)
        {
            Text = text;
        }
    }

    /// <summary>The text is complete (or stopped, or failed with <paramref name="error"/>): show it all with its actions.</summary>
    public void EndStream(string text, IReadOnlyList<ItemAction> actions, string? error)
    {
        Text = text;
        Actions = actions;
        Error = error;
        IsStreaming = false;
    }

    public void Close()
    {
        IsOpen = false;
        IsLoading = false;
        IsStreaming = false;
        Actions = [];
    }
}

/// <summary>One input of a form, with its value as text ("true"/"false" for a checkbox).</summary>
public sealed partial class FormFieldViewModel : ObservableObject
{
    public FormFieldViewModel(FormField field)
    {
        Field = field;
        Value = field.DefaultValue ?? (field.Kind == FormFieldKind.Checkbox ? "false" : string.Empty);
        SelectedOption = field.Options.FirstOrDefault(o => o.Value == Value);
    }

    public FormField Field { get; }

    public string Label => Field.Required ? Field.Label + " *" : Field.Label;

    public string AccessibleName => Field.Required ? Field.Label + ", required" : Field.Label;

    public string? Placeholder => Field.Placeholder;

    public string? Info => Field.Info;

    public bool HasInfo => !string.IsNullOrEmpty(Field.Info);

    public bool IsText => Field.Kind == FormFieldKind.Text;

    public bool IsMultiline => Field.Kind == FormFieldKind.MultilineText;

    public bool IsCheckbox => Field.Kind == FormFieldKind.Checkbox;

    public bool IsDropdown => Field.Kind == FormFieldKind.Dropdown;

    public int MaxLength => Field.MaxLength;

    public IReadOnlyList<FormOption> Options => Field.Options;

    [ObservableProperty]
    public partial string Value { get; set; }

    [ObservableProperty]
    public partial FormOption? SelectedOption { get; set; }

    public bool IsChecked
    {
        get => Value == "true";
        set
        {
            Value = value ? "true" : "false";
            OnPropertyChanged();
        }
    }

    partial void OnSelectedOptionChanged(FormOption? value) => Value = value?.Value ?? string.Empty;
}

/// <summary>A command's form in the launcher. Enter (or Ctrl/Cmd + Enter in a multi-line field) submits.</summary>
public sealed partial class FormViewModel : ObservableObject
{
    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial bool IsSubmitting { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SubmitLabel { get; private set; } = string.Empty;

    public ObservableCollection<FormFieldViewModel> Fields { get; } = [];

    public IFormCommand? Command { get; private set; }

    public bool HasError => Error is not null;

    public void Open(IFormCommand command)
    {
        Command = command;
        var form = command.Form;
        Title = form.Title;
        SubmitLabel = form.SubmitLabel;
        Fields.Clear();
        foreach (var field in form.Fields)
        {
            Fields.Add(new FormFieldViewModel(field));
        }

        Error = null;
        IsSubmitting = false;
        IsOpen = true;
    }

    public IReadOnlyDictionary<string, string> Values() =>
        Fields.ToDictionary(f => f.Field.Id, f => f.Value, StringComparer.Ordinal);

    public void Close()
    {
        IsOpen = false;
        Command = null;
        Fields.Clear();
        Error = null;
    }
}
