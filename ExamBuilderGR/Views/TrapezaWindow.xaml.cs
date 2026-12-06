using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using ExamBuilderGR.Services;
using ExamBuilderGR.ViewModels;

namespace ExamBuilderGR.Views;

/// <summary>
/// Αναζήτηση στην Τράπεζα Θεμάτων του ΙΕΠ και πέρασμα θεμάτων στο τρέχον διαγώνισμα.
/// Το παράθυρο μένει ανοιχτό μετά από κάθε πέρασμα, ώστε να προστεθούν διαδοχικά πολλά θέματα.
/// </summary>
public partial class TrapezaWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly TrapezaService _trapeza = new();
    private readonly TrapezaImportService _importer;
    private readonly Dictionary<(int Id, bool Solution), List<BitmapSource>> _previewCache = new();
    private IReadOnlyList<TrapezaItem> _allItems = [];
    private List<MaterialOption> _materials = new();
    private bool _restoringSelection;
    private int _previewRequest;

    public TrapezaWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _importer = new TrapezaImportService(_trapeza);

        QuestionNumberCombo.ItemsSource = new[] { "Όλα", "Θέμα 1", "Θέμα 2", "Θέμα 3", "Θέμα 4" };
        QuestionNumberCombo.SelectedIndex = 0;

        TargetSelectedRadio.Content = viewModel.SelectedSectionTitle is null
            ? "Στο τέλος του επιλεγμένου θέματος"
            : $"Στο τέλος του {viewModel.SelectedSectionTitle}";
        TargetSelectedRadio.IsEnabled = viewModel.SelectedSectionTitle is not null;

        Loaded += async (_, _) => await LoadTreeAsync(forceRefresh: false);
    }

    // ------------------------------------------------------------------ δομή μαθημάτων

    private async Task LoadTreeAsync(bool forceRefresh)
    {
        SetStatus("Φόρτωση μαθημάτων από την Τράπεζα Θεμάτων…");
        try
        {
            var tree = await _trapeza.GetTreeAsync(forceRefresh);
            _restoringSelection = true;
            TypeCombo.ItemsSource = tree;

            var (typeId, classId, lessonId) = _viewModel.TrapezaLastSelection;
            TypeCombo.SelectedItem = tree.FirstOrDefault(t => t.Id == typeId)
                                     ?? tree.FirstOrDefault(t => t.Name.Contains("Επαγγελματικό", StringComparison.OrdinalIgnoreCase))
                                     ?? tree.FirstOrDefault();
            if (classId is not null && ClassCombo.ItemsSource is IEnumerable<TrapezaClass> classes)
                ClassCombo.SelectedItem = classes.FirstOrDefault(c => c.Id == classId) ?? ClassCombo.SelectedItem;
            if (lessonId is not null && LessonCombo.ItemsSource is IEnumerable<TrapezaLesson> lessons)
                LessonCombo.SelectedItem = lessons.FirstOrDefault(l => l.Id == lessonId);

            _restoringSelection = false;
            SetStatus("Διάλεξε τάξη και μάθημα.");
            if (LessonCombo.SelectedItem is not null) await LoadItemsAsync();
        }
        catch (Exception ex)
        {
            _restoringSelection = false;
            SetStatus(ex.Message);
            ShowEmpty($"Η Τράπεζα Θεμάτων δεν είναι διαθέσιμη.\n{ex.Message}");
        }
    }

    private void TypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var type = TypeCombo.SelectedItem as TrapezaSchoolType;
        ClassCombo.ItemsSource = type?.Classes;
        ClassCombo.SelectedIndex = type?.Classes.Count > 0 ? 0 : -1;
    }

    private void ClassCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var cls = ClassCombo.SelectedItem as TrapezaClass;
        LessonCombo.ItemsSource = cls?.Lessons;
        LessonCombo.SelectedIndex = -1;
        ClearResults("Διάλεξε μάθημα");
    }

    private async void LessonCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoringSelection) return;
        await LoadItemsAsync();
    }

    // ------------------------------------------------------------------ θέματα

    private async Task LoadItemsAsync()
    {
        if (TypeCombo.SelectedItem is not TrapezaSchoolType type ||
            ClassCombo.SelectedItem is not TrapezaClass cls ||
            LessonCombo.SelectedItem is not TrapezaLesson lesson)
        {
            ClearResults("Διάλεξε μάθημα");
            return;
        }

        _viewModel.TrapezaLastSelection = (type.Id, cls.Id, lesson.Id);
        _materials = lesson.Material.OrderBy(m => m.ViewOrder).Select(m => new MaterialOption(m)).ToList();
        MaterialList.ItemsSource = _materials;

        SetStatus($"Φόρτωση θεμάτων: {lesson.Name}…");
        ResultsHeader.Text = "Φόρτωση…";
        try
        {
            _allItems = await _trapeza.GetItemsAsync(type.Id, cls.Id, lesson.Id);
            ApplyFilters();
            SetStatus($"{lesson.Name}: {_allItems.Count} θέματα στην Τράπεζα.");
        }
        catch (Exception ex)
        {
            _allItems = [];
            ApplyFilters();
            SetStatus(ex.Message);
            ShowEmpty($"Τα θέματα δεν φόρτωσαν.\n{ex.Message}");
        }
    }

    private void Filters_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) ApplyFilters();
    }

    private void Material_Changed(object sender, RoutedEventArgs e) => ApplyFilters();

    private void ClearMaterial_Click(object sender, RoutedEventArgs e)
    {
        foreach (var option in _materials) option.IsChecked = false;
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        IEnumerable<TrapezaItem> items = _allItems;

        var questionNumber = QuestionNumberCombo.SelectedIndex;
        if (questionNumber > 0) items = items.Where(item => item.Question == questionNumber);

        var selectedMaterials = _materials.Where(m => m.IsChecked).Select(m => m.Material.Id).ToHashSet();
        if (selectedMaterials.Count > 0)
            items = items.Where(item => item.Materials.Any(m => selectedMaterials.Contains(m.Id)));

        var search = SearchBox.Text?.Trim() ?? string.Empty;
        if (search.Length > 0)
            items = items.Where(item =>
                item.Id.ToString().Contains(search, StringComparison.OrdinalIgnoreCase) ||
                item.MaterialText.Contains(search, StringComparison.CurrentCultureIgnoreCase));

        var list = items.ToList();
        ItemsList.ItemsSource = list;
        ResultsHeader.Text = _allItems.Count == 0
            ? "Δεν υπάρχουν θέματα"
            : $"{list.Count} από {_allItems.Count} θέματα";

        if (list.Count == 0 && _allItems.Count > 0) ShowEmpty("Κανένα θέμα με αυτά τα φίλτρα.");
        else EmptyText.Visibility = Visibility.Collapsed;
    }

    private void ClearResults(string header)
    {
        _allItems = [];
        ItemsList.ItemsSource = null;
        MaterialList.ItemsSource = null;
        _materials = new();
        ResultsHeader.Text = header;
        EmptyText.Visibility = Visibility.Collapsed;
        ShowPreviewMessage("Διάλεξε ένα θέμα από τη λίστα.");
        ImportButton.IsEnabled = false;
    }

    private void ShowEmpty(string message)
    {
        EmptyText.Text = message;
        EmptyText.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------ προεπισκόπηση

    private async void ItemsList_SelectionChanged(object sender, SelectionChangedEventArgs e) => await ShowPreviewAsync();

    private async void PreviewKind_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) await ShowPreviewAsync();
    }

    private async Task ShowPreviewAsync()
    {
        var request = ++_previewRequest;
        if (ItemsList.SelectedItem is not TrapezaItem item)
        {
            ImportButton.IsEnabled = false;
            ShowPreviewMessage("Διάλεξε ένα θέμα από τη λίστα.");
            return;
        }

        ImportButton.IsEnabled = item.HasStatementDoc || item.HasStatementPdf;
        var solution = ShowSolutionRadio.IsChecked == true;
        PreviewTitle.Text = $"Κωδ. {item.Id} · {item.QuestionLabel}";

        if (solution ? !item.HasSolutionPdf : !item.HasStatementPdf)
        {
            ShowPreviewMessage(solution ? "Δεν υπάρχει PDF απάντησης." : "Δεν υπάρχει PDF εκφώνησης.");
            return;
        }

        if (!_previewCache.TryGetValue((item.Id, solution), out var pages))
        {
            ShowPreviewMessage("Λήψη θέματος…");
            try
            {
                var pdf = await _trapeza.GetFileAsync(item.Id, solution ? TrapezaFileType.SolutionPdf : TrapezaFileType.StatementPdf);
                if (pdf is null)
                {
                    if (request == _previewRequest) ShowPreviewMessage("Το αρχείο δεν βρέθηκε στην Τράπεζα.");
                    return;
                }

                var rendered = await TrapezaDocumentService.RenderPdfAsync(pdf);
                pages = rendered.Select(page => ToBitmap(page.Png)).ToList();
                _previewCache[(item.Id, solution)] = pages;
            }
            catch (Exception ex)
            {
                if (request == _previewRequest) ShowPreviewMessage(ex.Message);
                return;
            }
        }

        if (request != _previewRequest) return; // ο χρήστης διάλεξε ήδη άλλο θέμα
        PreviewPages.ItemsSource = pages;
        PreviewMessage.Visibility = Visibility.Collapsed;
        PreviewScroll.ScrollToTop();
    }

    private void ShowPreviewMessage(string message)
    {
        PreviewPages.ItemsSource = null;
        PreviewMessage.Text = message;
        PreviewMessage.Visibility = Visibility.Visible;
    }

    private static BitmapSource ToBitmap(byte[] png)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        return image;
    }

    // ------------------------------------------------------------------ πέρασμα

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (ItemsList.SelectedItem is not TrapezaItem item) return;

        ImportButton.IsEnabled = false;
        SetStatus($"Πέρασμα θέματος {item.Id}…");
        try
        {
            var mode = ModeImageRadio.IsChecked == true ? TrapezaImportMode.PdfImage : TrapezaImportMode.Text;
            var result = await _importer.BuildAsync(item, mode, IncludeSolutionCheck.IsChecked == true);
            var message = _viewModel.AddFromTrapeza(result, asNewSection: TargetNewRadio.IsChecked == true);

            // Μετά το πρώτο πέρασμα, τα επόμενα πάνε από προεπιλογή στο ίδιο θέμα.
            TargetSelectedRadio.Content = $"Στο τέλος του {_viewModel.SelectedSectionTitle}";
            TargetSelectedRadio.IsEnabled = true;

            SetStatus(result.Notes.Count == 0 ? message : $"{message} {string.Join(" ", result.Notes)}");
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message);
            MessageBox.Show(this, ex.Message, "Τράπεζα Θεμάτων", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            ImportButton.IsEnabled = ItemsList.SelectedItem is TrapezaItem;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadTreeAsync(forceRefresh: true);

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void SetStatus(string message) => StatusText.Text = message;

    /// <summary>Ενότητα ύλης με κουτάκι επιλογής για το φίλτρο.</summary>
    private sealed class MaterialOption(TrapezaMaterial material) : INotifyPropertyChanged
    {
        private bool _isChecked;
        public TrapezaMaterial Material { get; } = material;
        public string Name => Material.Name;

        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                Raise();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
