using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExamBuilderGR.Services;

namespace ExamBuilderGR.Views;

/// <summary>
/// Λίστα όλων των αποθηκευμένων αξιολογήσεων με φίλτρα (χρονιά, τμήμα, μάθημα, τετράμηνο, είδος).
/// </summary>
public partial class HistoryWindow : Window
{
    private const string All = "Όλα";

    private readonly string _examsFolder;
    private readonly IReadOnlyList<string> _extraFiles;
    private List<ExamHistoryEntry> _entries = new();
    private bool _updatingFilters;

    /// <summary>Το αρχείο που διάλεξε ο χρήστης να ανοίξει.</summary>
    public string? SelectedFile { get; private set; }

    public HistoryWindow(string examsFolder, IReadOnlyList<string> extraFiles)
    {
        InitializeComponent();
        _examsFolder = examsFolder;
        _extraFiles = extraFiles;
        Loaded += (_, _) => Reload();
    }

    private void Reload()
    {
        _entries = ExamHistoryService.Load(_examsFolder, _extraFiles);

        _updatingFilters = true;
        Fill(YearFilter, _entries.Select(e => e.Year));
        Fill(SectionFilter, _entries.Select(e => e.Section));
        Fill(CourseFilter, _entries.Select(e => e.Course));
        Fill(TermFilter, _entries.Select(e => e.Term));
        Fill(KindFilter, _entries.Select(e => e.KindLabel));
        _updatingFilters = false;

        ApplyFilters();
    }

    private static void Fill(ComboBox combo, IEnumerable<string> values)
    {
        var previous = combo.SelectedItem as string;
        var items = new List<string> { All };
        items.AddRange(values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct().OrderBy(v => v));
        combo.ItemsSource = items;
        combo.SelectedItem = previous is not null && items.Contains(previous) ? previous : All;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && !_updatingFilters) ApplyFilters();
    }

    private void ApplyFilters()
    {
        IEnumerable<ExamHistoryEntry> items = _entries;
        items = Filter(items, YearFilter, e => e.Year);
        items = Filter(items, SectionFilter, e => e.Section);
        items = Filter(items, CourseFilter, e => e.Course);
        items = Filter(items, TermFilter, e => e.Term);
        items = Filter(items, KindFilter, e => e.KindLabel);

        var search = SearchBox.Text?.Trim() ?? string.Empty;
        if (search.Length > 0)
            items = items.Where(e => e.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase));

        var list = items.ToList();
        EntriesList.ItemsSource = list;

        var projects = list.Count(e => e.Kind == Models.AssessmentKind.Project);
        SummaryText.Text = $"{list.Count} από {_entries.Count} αξιολογήσεις" +
                           (projects > 0 ? $" · {projects} εργασίες τετραμήνου" : string.Empty) +
                           $" · {list.Count(e => e.InGradebook)} στο GradeBook";

        EmptyText.Text = _entries.Count == 0
            ? "Δεν υπάρχουν ακόμη αποθηκευμένα διαγωνίσματα."
            : "Καμία αξιολόγηση με αυτά τα φίλτρα.";
        EmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static IEnumerable<ExamHistoryEntry> Filter(IEnumerable<ExamHistoryEntry> items, ComboBox combo,
        Func<ExamHistoryEntry, string> selector) =>
        combo.SelectedItem is string value && value != All ? items.Where(e => selector(e) == value) : items;

    private void EntriesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var hasSelection = EntriesList.SelectedItem is ExamHistoryEntry;
        OpenButton.IsEnabled = hasSelection;
        FolderButton.IsEnabled = hasSelection;
    }

    private void EntriesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (EntriesList.SelectedItem is ExamHistoryEntry) Open_Click(sender, e);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (EntriesList.SelectedItem is not ExamHistoryEntry entry) return;
        SelectedFile = entry.FilePath;
        DialogResult = true;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (EntriesList.SelectedItem is not ExamHistoryEntry entry) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{entry.FilePath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
