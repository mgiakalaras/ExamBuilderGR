using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ExamBuilderGR.Models;
using ExamBuilderGR.Services;

namespace ExamBuilderGR.Views;

/// <summary>
/// Επιβεβαίωση και προσθήκη αξιολόγησης σε κριτήριο του GradeBook GR.
/// Η εγγραφή γίνεται μόνο όταν ο χρήστης πατήσει «Προσθήκη στο GradeBook».
/// </summary>
public partial class GradebookPushWindow : Window
{
    private readonly string _databasePath;
    private readonly GradebookLink _link;

    public int? AssessmentId { get; private set; }
    public string? CriterionName { get; private set; }
    public string? BackupPath { get; private set; }

    public GradebookPushWindow(string databasePath, GradebookLink link, string title, DateTime date, AssessmentKind kind)
    {
        InitializeComponent();
        _databasePath = databasePath;
        _link = link;

        TeachingText.Text = link.Summary;
        TitleBox.Text = title;
        DatePick.SelectedDate = date;

        Loaded += (_, _) => LoadCriteria(kind);
    }

    private void LoadCriteria(AssessmentKind kind)
    {
        if (_link.TermId is not int termId)
        {
            ShowMessage("Η σύνδεση δεν έχει τετράμηνο. Ξανακάνε «Σύνδεση με GradeBook» και διάλεξε τετράμηνο.");
            return;
        }

        try
        {
            if (!GradebookPasswordWindow.EnsureUnlocked(_databasePath, this))
            {
                ShowMessage("Χρειάζεται ο κωδικός του GradeBook.");
                return;
            }

            var criteria = GradebookService.LoadCriteria(_databasePath, _link.TeachingId, termId);
            if (criteria.Count == 0)
            {
                ShowMessage("Η ανάθεση δεν έχει ακόμη κριτήρια για αυτό το τετράμηνο. Άνοιξε μία φορά το βαθμολόγιό της στο GradeBook ώστε να δημιουργηθούν.");
                return;
            }

            CriteriaList.ItemsSource = criteria;

            // Πρόταση κριτηρίου με βάση το είδος: «Εργασία» για εργασία τετραμήνου, «Διαγώνισμα/Τεστ/Γραπτά» αλλιώς.
            CriteriaList.SelectedItem = GradebookService.SuggestCriterion(criteria, kind);
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message);
        }
    }

    private void CriteriaList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        AddButton.IsEnabled = CriteriaList.SelectedItem is GbCriterion;

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (CriteriaList.SelectedItem is not GbCriterion criterion) return;

        var title = TitleBox.Text.Trim();
        if (title.Length == 0)
        {
            MessageBox.Show(this, "Γράψε τίτλο για την αξιολόγηση.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var weightText = (WeightBox.Text ?? "1").Replace('.', ',');
        if (!decimal.TryParse(weightText, NumberStyles.Number, CultureInfo.GetCultureInfo("el-GR"), out var weight) || weight <= 0)
        {
            MessageBox.Show(this, "Το βάρος πρέπει να είναι θετικός αριθμός (π.χ. 1).", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var (id, backup) = GradebookService.AddAssessment(_databasePath, criterion.Id, title,
                DatePick.SelectedDate ?? DateTime.Today, weight);
            AssessmentId = id;
            CriterionName = criterion.Name;
            BackupPath = backup;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void ShowMessage(string message)
    {
        MessageText.Text = message;
        MessageText.Visibility = Visibility.Visible;
    }
}
