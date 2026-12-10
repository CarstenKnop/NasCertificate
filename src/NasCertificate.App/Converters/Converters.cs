using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using NasCertificate.App.ViewModels;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Wizard;

namespace NasCertificate.App.Converters;

/// <summary>Looks a brush up in the application's theme.</summary>
internal static class ThemeBrush
{
    public static object Get(string key) =>
        Application.Current?.TryFindResource(key) ?? Brushes.Gray;
}

/// <summary>
/// The colour that goes with a step's state. Parameter <c>Wash</c> returns the faint
/// background tint instead of the solid colour. The state is always shown as a word too.
/// </summary>
public sealed class StepStateToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var wash = parameter as string == "Wash";

        var key = value switch
        {
            StepState.Running => wash ? "Brush.AccentWash" : "Brush.Accent",
            StepState.NeedsInput => wash ? "Brush.AccentWash" : "Brush.Accent",
            StepState.WaitingForYou => wash ? "Brush.WarningWash" : "Brush.Warning",
            StepState.Done => wash ? "Brush.GoodWash" : "Brush.Good",
            StepState.Failed => wash ? "Brush.CriticalWash" : "Brush.Critical",
            _ => wash ? "Brush.NeutralWash" : "Brush.InkMuted"
        };

        return ThemeBrush.Get(key);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>An icon for a step's state (Segoe Fluent Icons).</summary>
public sealed class StepStateToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        StepState.Running => "",
        StepState.WaitingForYou => "",
        StepState.NeedsInput => "",
        StepState.Done => "",
        StepState.Skipped => "",
        StepState.Failed => "",
        _ => ""
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>The colour for a log level. Parameter <c>Wash</c> gives the background tint.</summary>
public sealed class LogLevelToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value switch
        {
            LogLevel.Success => "Brush.Good",
            LogLevel.Warning => "Brush.Warning",
            LogLevel.Error => "Brush.Critical",
            LogLevel.Trace => "Brush.InkFaint",
            _ => "Brush.InkSecondary"
        };

        return ThemeBrush.Get(key);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>The level as a short word, so a log line never relies on colour.</summary>
public sealed class LogLevelToWordConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        LogLevel.Success => "OK",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        LogLevel.Trace => "detail",
        _ => "info"
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>The colour for a part of the route picture. Parameter <c>Wash</c> gives the background tint.</summary>
public sealed class DiagramLevelToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var wash = parameter as string == "Wash";

        var key = value switch
        {
            DiagramLevel.Ready => wash ? "Brush.GoodWash" : "Brush.Good",
            DiagramLevel.Active => wash ? "Brush.AccentWash" : "Brush.Accent",
            _ => wash ? "Brush.NeutralWash" : "Brush.InkFaint"
        };

        return ThemeBrush.Get(key);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>
/// True (or a non-empty string, or any object) becomes Visible; everything else Collapsed.
/// Parameter <c>Invert</c> turns it round.
/// </summary>
public sealed class VisibleWhenConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var shown = value switch
        {
            bool flag => flag,
            string text => text.Length > 0,
            null => false,
            _ => true
        };

        if (parameter as string == "Invert")
        {
            shown = !shown;
        }

        return shown ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>A time of day for a log line.</summary>
public sealed class TimeOfDayConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is DateTimeOffset moment
            ? moment.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
