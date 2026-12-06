using System.Windows;
using System.Windows.Input;
using ExamBuilderGR.Services;

namespace ExamBuilderGR.Views;

/// <summary>Ζητά τον κωδικό του GradeBook GR και ξεκλειδώνει τη βάση για αυτή τη συνεδρία.</summary>
public partial class GradebookPasswordWindow : Window
{
    private readonly string _databasePath;

    private GradebookPasswordWindow(string databasePath)
    {
        InitializeComponent();
        _databasePath = databasePath;
        Loaded += (_, _) => PasswordInput.Focus();
    }

    /// <summary>
    /// Επιστρέφει true αν η βάση δεν έχει κωδικό ή ξεκλειδώθηκε τώρα· false αν ο χρήστης ακύρωσε.
    /// </summary>
    public static bool EnsureUnlocked(string databasePath, Window? owner)
    {
        if (GradebookService.IsUnlocked(databasePath)) return true;
        var dialog = new GradebookPasswordWindow(databasePath) { Owner = owner ?? Application.Current.MainWindow };
        return dialog.ShowDialog() == true;
    }

    private void Unlock_Click(object sender, RoutedEventArgs e)
    {
        var password = PasswordInput.Password;
        if (string.IsNullOrEmpty(password))
        {
            ShowError("Γράψε τον κωδικό.");
            return;
        }

        UnlockButton.IsEnabled = false;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            // Το ξεκλείδωμα (PBKDF2 600.000 επαναλήψεις) θέλει περίπου ένα δευτερόλεπτο.
            if (GradebookService.TryUnlock(_databasePath, password))
            {
                DialogResult = true;
                return;
            }

            ShowError("Λάθος κωδικός.");
            PasswordInput.SelectAll();
            PasswordInput.Focus();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            UnlockButton.IsEnabled = true;
        }
    }

    private void PasswordInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Unlock_Click(sender, e);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
