using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using ExamBuilderGR.Services;

namespace ExamBuilderGR;

public partial class App : Application
{
    public App()
    {
        // Επιτρέπει πληκτρολόγηση δεκαδικών (π.χ. «2,5») σε TextBox με UpdateSourceTrigger=PropertyChanged
        // χωρίς να «τρώγεται» το κόμμα. Πρέπει να οριστεί πριν δημιουργηθεί οποιοδήποτε TextBox.
        FrameworkCompatibilityPreferences.KeepTextBoxDisplaySynchronizedWithTextProperty = false;

        // Ελληνική μορφοποίηση αριθμών και ημερομηνιών σε όλα τα bindings (2,5 μονάδες, 17/7/2026).
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(PointsFormat.Greek.IetfLanguageTag)));

        ThemeManager.RegisterWindowHook();
    }

    /// <summary>
    /// Στα πεδία μονάδων η τελεία μετατρέπεται σε κόμμα, ώστε το «2.5» να γίνεται 2,5 και όχι 25.
    /// </summary>
    private void PointsTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.Text != "." || sender is not TextBox textBox) return;

        e.Handled = true;
        var caret = textBox.CaretIndex;
        var text = textBox.Text ?? string.Empty;
        if (textBox.SelectionLength > 0)
        {
            text = text.Remove(textBox.SelectionStart, textBox.SelectionLength);
            caret = textBox.SelectionStart;
        }

        textBox.Text = text.Insert(caret, ",");
        textBox.CaretIndex = caret + 1;
    }
}
