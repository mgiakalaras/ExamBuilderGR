using System.Globalization;
using System.Windows;
using System.Windows.Data;
using ExamBuilderGR.Models;

namespace ExamBuilderGR.ViewModels;

/// <summary>
/// True όταν οι δύο τιμές είναι το ίδιο αντικείμενο (π.χ. επιλεγμένο υποερώτημα στη δομή).
/// </summary>
public sealed class ReferenceEqualsConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length >= 2 && values[0] is not null && ReferenceEquals(values[0], values[1]);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Σύντομη ετικέτα τύπου ερώτησης για τη δομή του διαγωνίσματος.
/// </summary>
public sealed class QuestionTypeShortConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value switch
        {
            QuestionType.TrueFalse => "Σ/Λ",
            QuestionType.Matching => "Αντιστ.",
            QuestionType.FillBlank => "Κενά",
            QuestionType.MultipleChoice => "Πολλ. επιλ.",
            _ => "Ανάπτυξη"
        };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>
/// Εμφανίζει στοιχεία μόνο όταν η ακέραια τιμή είναι μεγαλύτερη από την παράμετρο (προεπιλογή 1).
/// </summary>
public sealed class GreaterThanToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var threshold = parameter is string text && int.TryParse(text, out var parsed) ? parsed : 1;
        return value is int number && number > threshold ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
