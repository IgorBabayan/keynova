using System.Globalization;
using Avalonia.Data.Converters;
using Keynova.Presentation.ViewModels;

namespace Keynova.Presentation.Controls;

public sealed class NoticeKindConverter(NoticeKind kind) : IValueConverter
{
    public static NoticeKindConverter Error { get; } = new(NoticeKind.Error);

    public static NoticeKindConverter Success { get; } = new(NoticeKind.Success);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is NoticeKind actual && actual == kind;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
