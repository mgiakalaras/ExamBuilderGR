using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExamBuilderGR.Models;
using ExamBuilderGR.Services;
using Microsoft.Win32;

namespace ExamBuilderGR.Views;

/// <summary>Επιλογή ανάθεσης (τμήμα · μάθημα) και τετραμήνου από τη βάση του GradeBook GR.</summary>
public partial class GradebookPickerWindow : Window
{
    private GbCatalog? _catalog;

    public string DatabasePath { get; private set; }
    public GradebookLink? Result { get; private set; }
    public bool FillExamFields => FillFieldsCheck.IsChecked == true;

    public GradebookPickerWindow(string databasePath, GradebookLink? current)
    {
        InitializeComponent();
        DatabasePath = databasePath;
        Loaded += (_, _) => LoadCatalog(current);
    }

    private void LoadCatalog(GradebookLink? current)
    {
        DbPathText.Text = DatabasePath + (GradebookService.IsProtected(DatabasePath) ? "  (με κωδικό)" : string.Empty);
        DbPathText.ToolTip = DatabasePath;
        try
        {
            if (System.IO.File.Exists(DatabasePath) && !GradebookPasswordWindow.EnsureUnlocked(DatabasePath, this))
            {
                ShowMessage("Χρειάζεται ο κωδικός του GradeBook για να εμφανιστούν τα τμήματα και τα μαθήματα.");
                return;
            }

            _catalog = GradebookService.LoadCatalog(DatabasePath);
            if (_catalog.Teachings.Count == 0)
            {
                ShowMessage("Η βάση δεν έχει ακόμη αναθέσεις (μαθήματα σε τμήματα). Πρόσθεσέ τες πρώτα στο GradeBook.");
                return;
            }

            var schools = _catalog.Teachings.Select(t => t.SchoolName).Distinct().ToList();
            SchoolCombo.ItemsSource = schools;
            SchoolCombo.SelectedItem = current is not null && schools.Contains(current.SchoolName)
                ? current.SchoolName
                : schools[0];

            if (current is not null)
            {
                if (YearCombo.Tag is List<GbTeaching> years)
                {
                    var index = years.FindIndex(y => y.YearId == current.YearId);
                    if (index >= 0) YearCombo.SelectedIndex = index;
                }

                TeachingsList.SelectedItem = (TeachingsList.ItemsSource as IEnumerable<GbTeaching>)?
                    .FirstOrDefault(t => t.TeachingId == current.TeachingId);
                if (current.TermId is int termId && TermCombo.ItemsSource is IEnumerable<GbTerm> terms)
                    TermCombo.SelectedItem = terms.FirstOrDefault(t => t.Id == termId) ?? TermCombo.SelectedItem;
            }
        }
        catch (Exception ex)
        {
            _catalog = null;
            SchoolCombo.ItemsSource = null;
            YearCombo.ItemsSource = null;
            TermCombo.ItemsSource = null;
            TeachingsList.ItemsSource = null;
            ShowMessage(ex.Message);
        }
    }

    private void SchoolCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_catalog is null || SchoolCombo.SelectedItem is not string school) return;
        var years = _catalog.Teachings.Where(t => t.SchoolName == school)
            .GroupBy(t => t.YearId)
            .Select(g => g.First())
            .ToList();
        YearCombo.ItemsSource = years.Select(y => y.YearLabel + (y.YearIsActive ? string.Empty : " (αρχείο)")).ToList();
        YearCombo.Tag = years;
        var active = years.FindIndex(y => y.YearIsActive);
        YearCombo.SelectedIndex = active >= 0 ? active : 0;
    }

    private void YearCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_catalog is null || YearCombo.Tag is not List<GbTeaching> years || YearCombo.SelectedIndex < 0) return;
        var year = years[YearCombo.SelectedIndex];

        var teachings = _catalog.Teachings.Where(t => t.YearId == year.YearId).ToList();
        TeachingsList.ItemsSource = teachings;
        MessageText.Visibility = teachings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var terms = _catalog.Terms.Where(t => t.YearId == year.YearId).ToList();
        TermCombo.ItemsSource = terms;
        // Προεπιλογή: το πρώτο μη κλειδωμένο τετράμηνο.
        TermCombo.SelectedItem = terms.FirstOrDefault(t => !t.IsLocked) ?? terms.LastOrDefault();
        OkButton.IsEnabled = false;
    }

    private void TeachingsList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        OkButton.IsEnabled = TeachingsList.SelectedItem is GbTeaching;

    private void TeachingsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TeachingsList.SelectedItem is GbTeaching) Ok_Click(sender, e);
    }

    private void ChangeDb_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Βάση του GradeBook GR (gradebook.db)",
            Filter = "Βάση GradeBook (gradebook.db)|gradebook.db|Βάσεις SQLite (*.db)|*.db",
            FileName = "gradebook.db",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        DatabasePath = dialog.FileName;
        MessageText.Visibility = Visibility.Collapsed;
        LoadCatalog(null);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (TeachingsList.SelectedItem is not GbTeaching teaching) return;
        var term = TermCombo.SelectedItem as GbTerm;

        Result = new GradebookLink
        {
            SchoolId = teaching.SchoolId,
            SchoolName = teaching.SchoolName,
            YearId = teaching.YearId,
            YearLabel = teaching.YearLabel,
            TermId = term?.Id,
            TermNumber = term?.Number,
            TeachingId = teaching.TeachingId,
            CourseId = teaching.CourseId,
            CourseName = teaching.CourseName,
            SectionId = teaching.SectionId,
            SectionName = teaching.SectionName,
            GradeLevelName = teaching.GradeLevelName
        };
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void ShowMessage(string message)
    {
        MessageText.Text = message;
        MessageText.Visibility = Visibility.Visible;
    }
}
