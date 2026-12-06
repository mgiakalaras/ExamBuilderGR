using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ExamBuilderGR.Models;
using ExamBuilderGR.Services;
using ExamBuilderGR.Views;
using Microsoft.Win32;

namespace ExamBuilderGR.ViewModels;

public sealed record QuestionTypeOption(QuestionType Value, string Label);
public sealed record AnswerAreaTypeOption(AnswerAreaType Value, string Label);
public sealed record BooleanAnswerOption(bool Value, string Label);
public sealed record IntOption(int Value, string Label);
public sealed record KindOption(AssessmentKind Value, string Label);

public sealed class MainViewModel : INotifyPropertyChanged
{
    private static readonly string[] GreekLetters = ["Α", "Β", "Γ", "Δ", "Ε", "ΣΤ", "Ζ", "Η"];

    private readonly ExamStorageService _storage = new();
    private readonly ExamTemplateService _templateService = new();
    private readonly QuestionBankService _questionBankService = new();
    private readonly AppSettingsService _appSettingsService;
    private readonly AppSettings _appSettings;
    private readonly DispatcherTimer _autosaveTimer;
    private SchoolProfile _school = new();
    private ExamDocument _exam = CreateSampleExam();
    private ExamSection? _selectedSection;
    private ExamQuestion? _selectedQuestion;
    private string _statusMessage = "Έτοιμο";
    private string _selectedTheme = ThemeManager.DefaultTheme;
    private bool _isDirty;
    private int _workspaceTabIndex = 1;
    private string _cleanExamSnapshot = string.Empty;
    private string? _currentFilePath;
    private int _previewGroupIndex;
    private bool _autosaveRunning;
    private bool _gradebookPasswordDeclined;
    private readonly HashSet<Guid> _criterionChoiceDeclined = new();

    public SchoolProfile School
    {
        get => _school;
        private set
        {
            if (!Set(ref _school, value)) return;
            InvalidatePreview();
        }
    }

    public ExamDocument Exam
    {
        get => _exam;
        private set
        {
            if (ReferenceEquals(_exam, value)) return;
            UnwireExam(_exam);
            NormalizeExam(value);
            _exam = value;
            WireExam(_exam);
            Raise();
            RefreshGroupNames();
            _previewGroupIndex = 0;
            Raise(nameof(PreviewGroupIndex));
            RaiseDerivedExamProperties();
            if (_exam.IsProject) WorkspaceTabIndex = 0;
            InvalidatePreview();
        }
    }

    public ObservableCollection<string> Themes { get; } = new(ThemeManager.AvailableThemes);

    public IReadOnlyList<QuestionTypeOption> QuestionTypes { get; } =
    [
        new(QuestionType.Development, "Ανάπτυξης"),
        new(QuestionType.TrueFalse, "Σωστό / Λάθος"),
        new(QuestionType.Matching, "Αντιστοίχισης"),
        new(QuestionType.FillBlank, "Συμπλήρωσης κενού"),
        new(QuestionType.MultipleChoice, "Πολλαπλής επιλογής")
    ];

    public IReadOnlyList<AnswerAreaTypeOption> AnswerAreaTypes { get; } =
    [
        new(AnswerAreaType.Lines, "Γραμμές απάντησης"),
        new(AnswerAreaType.BlankBox, "Κενό πλαίσιο"),
        new(AnswerAreaType.None, "Χωρίς χώρο απάντησης")
    ];

    public IReadOnlyList<BooleanAnswerOption> BooleanAnswers { get; } =
    [
        new(true, "Σωστό"),
        new(false, "Λάθος")
    ];

    public ExamSection? SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (Set(ref _selectedSection, value)) Raise(nameof(SelectedSectionTitle));
        }
    }

    public ExamQuestion? SelectedQuestion
    {
        get => _selectedQuestion;
        set
        {
            if (!Set(ref _selectedQuestion, value)) return;
            SelectedSection = value is null ? SelectedSection : Exam.Sections.FirstOrDefault(s => s.Questions.Contains(value));
            Raise(nameof(HasSelectedQuestion));
        }
    }

    public bool HasSelectedQuestion => SelectedQuestion is not null;

    public IReadOnlyList<IntOption> ScaleOptions { get; } =
    [
        new(100, "Με άριστα το 100"),
        new(20, "Με άριστα το 20")
    ];

    public IReadOnlyList<IntOption> GroupCountOptions { get; } =
    [
        new(1, "Χωρίς ομάδες"),
        new(2, "Ομάδες Α και Β"),
        new(3, "Ομάδες Α, Β, Γ"),
        new(4, "Ομάδες Α, Β, Γ, Δ")
    ];

    public IReadOnlyList<KindOption> KindOptions { get; } =
    [
        new(AssessmentKind.Exam, "Διαγώνισμα"),
        new(AssessmentKind.Test, "Τεστ / ολιγόλεπτο"),
        new(AssessmentKind.Project, "Εργασία τετραμήνου"),
        new(AssessmentKind.FinalExam, "Γραπτή εξέταση (προαγωγικές/απολυτήριες)")
    ];

    public bool IsProject => Exam.IsProject;
    public bool IsNotProject => !Exam.IsProject;

    public bool HasGradebookLink => Exam.Gradebook is not null;
    public string GradebookSummary => Exam.Gradebook is not null
        ? $"{Exam.Gradebook.Summary} · {Exam.Gradebook.SchoolName}"
        : GradebookDatabaseState;

    /// <summary>Κατάσταση της βάσης του GradeBook όταν το διαγώνισμα δεν έχει ακόμη συνδεθεί με τμήμα.</summary>
    private string GradebookDatabaseState
    {
        get
        {
            var path = GradebookDbPath;
            if (!File.Exists(path))
                return "Δεν βρέθηκε βάση του GradeBook GR σε αυτόν τον υπολογιστή. Αν χρησιμοποιείς φορητό GradeBook, πάτα «Τμήμα / μάθημα» και διάλεξε το gradebook.db.";
            var protectedNote = GradebookService.IsProtected(path) ? " (με κωδικό· θα σου ζητηθεί μία φορά)" : string.Empty;
            return $"✓ Βρέθηκε το GradeBook GR{protectedNote}. Το διαγώνισμα δεν έχει συνδεθεί ακόμη με τμήμα: πάτα «Τμήμα / μάθημα από GradeBook…».";
        }
    }
    public string GradebookAssessmentText => Exam.Gradebook?.AssessmentId is null
        ? string.Empty
        : $"✓ Υπάρχει στο GradeBook ως αξιολόγηση (κριτήριο «{Exam.Gradebook.CriterionName}»).";
    public bool CanPushToGradebook => Exam.Gradebook is not null && Exam.Gradebook.AssessmentId is null;

    private string GradebookDbPath => GradebookService.ResolvePath(_appSettings.GradebookDbPath);

    public bool HasGroups => Exam.GroupCount > 1;
    private IReadOnlyList<string> _groupNames = ExamVariantService.GetGroupNames(1);

    /// <summary>
    /// Ονόματα ομάδων για τον επιλογέα της προεπισκόπησης. Δημιουργείται ξανά μόνο όταν αλλάζει
    /// το πλήθος ομάδων, ώστε να μη χάνεται η επιλεγμένη ομάδα όσο πληκτρολογείς.
    /// </summary>
    public IReadOnlyList<string> GroupNames => _groupNames;

    private void RefreshGroupNames()
    {
        if (_groupNames.Count == Exam.GroupCount) return;
        _groupNames = ExamVariantService.GetGroupNames(Exam.GroupCount);
        Raise(nameof(GroupNames));
    }

    /// <summary>
    /// Η ομάδα που εμφανίζεται στην προεπισκόπηση. Η ίδια τυπώνεται και εξάγεται σε PDF.
    /// </summary>
    public int PreviewGroupIndex
    {
        get => _previewGroupIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, Math.Max(0, Exam.GroupCount - 1));
            var changed = Set(ref _previewGroupIndex, clamped);

            // Αν ο επιλογέας έστειλε μη έγκυρη τιμή (π.χ. -1 όταν αλλάζει η λίστα), τον ξανασυγχρονίζουμε.
            if (clamped != value)
                Application.Current?.Dispatcher.InvokeAsync(() => Raise(nameof(PreviewGroupIndex)));

            if (!changed) return;
            Raise(nameof(GroupsSummary));
            Raise(nameof(ExportScopeLabel));
            InvalidatePreview();
        }
    }

    public string CurrentGroupLabel => ExamVariantService.GetGroupLabel(PreviewGroupIndex);
    public string GroupsSummary => $"{Exam.GroupCount} ομάδες · προβολή {CurrentGroupLabel}";
    public string ExportScopeLabel => $"Ενέργειες για την Ομάδα {CurrentGroupLabel}";

    public string TotalPointsText => $"{PointsFormat.Format(Exam.TotalPoints)} / {Exam.MaxPoints}";
    public bool PointsOk => Exam.TotalPoints == Exam.MaxPoints;

    public string ExamSubtitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Exam.Subject)) parts.Add(Exam.Subject);
            if (!string.IsNullOrWhiteSpace(Exam.Grade)) parts.Add(Exam.Grade);
            if (!string.IsNullOrWhiteSpace(Exam.ClassSection)) parts.Add($"Τμήμα {Exam.ClassSection}");
            parts.Add(Exam.ExamDate.ToString("dd/MM/yyyy", PointsFormat.Greek));
            if (Exam.DurationMinutes > 0) parts.Add($"{Exam.DurationMinutes} λεπτά");
            return string.Join("  ·  ", parts);
        }
    }

    public string? CurrentFilePath
    {
        get => _currentFilePath;
        private set
        {
            if (!Set(ref _currentFilePath, value)) return;
            Raise(nameof(FileDisplayName));
            Raise(nameof(WindowTitle));
        }
    }

    public string FileDisplayName => string.IsNullOrWhiteSpace(CurrentFilePath)
        ? "Νέο διαγώνισμα · δεν έχει αποθηκευτεί"
        : Path.GetFileName(CurrentFilePath);

    public IReadOnlyList<string> RecentFiles => _appSettings.RecentFiles.Select(AppPaths.FromStoredPath).ToList();

    public int WorkspaceTabIndex
    {
        get => _workspaceTabIndex;
        set => Set(ref _workspaceTabIndex, Math.Clamp(value, 0, 2));
    }
    public string TotalStatus
    {
        get
        {
            var difference = Exam.MaxPoints - Exam.TotalPoints;
            if (difference == 0) return $"Οι μονάδες είναι σωστές ({Exam.MaxPoints}).";
            return difference > 0
                ? $"Λείπουν {PointsFormat.Format(difference)} μονάδες για το {Exam.MaxPoints}."
                : $"Περισσεύουν {PointsFormat.Format(-difference)} μονάδες από το {Exam.MaxPoints}.";
        }
    }
    public string StatusMessage { get => _statusMessage; set => Set(ref _statusMessage, value); }
    public string AppSignature => AppInfo.ShortSignature + (AppPaths.IsPortable ? " • Φορητή (USB)" : string.Empty);
    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (!Set(ref _isDirty, value)) return;
            Raise(nameof(DocumentState));
            Raise(nameof(WindowTitle));
        }
    }
    public bool HasUnsavedChanges
    {
        get
        {
            if (IsDirty) return true;
            try
            {
                return !string.Equals(CreateExamSnapshot(Exam), _cleanExamSnapshot, StringComparison.Ordinal);
            }
            catch
            {
                return IsDirty;
            }
        }
    }

    public string DocumentState => IsDirty ? "● Μη αποθηκευμένες αλλαγές" : "✓ Αποθηκευμένο";
    public string WindowTitle =>
        $"{(IsDirty ? "● " : string.Empty)}{(string.IsNullOrWhiteSpace(CurrentFilePath) ? Exam.Title : Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(CurrentFilePath)))} — {AppInfo.ProductName} v{AppInfo.Version}";

    public string SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || !Set(ref _selectedTheme, value)) return;
            ThemeManager.Apply(value);
            School.ThemeName = value;
            StatusMessage = $"Εφαρμόστηκε το θέμα: {value}";
            _ = SaveThemePreferenceAsync();
        }
    }

    public ICommand SaveCommand { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand OpenRecentCommand { get; }
    public ICommand ClearRecentCommand { get; }
    public ICommand MoveSectionUpCommand { get; }
    public ICommand MoveSectionDownCommand { get; }
    public ICommand DuplicateSectionCommand { get; }
    public ICommand RenumberSectionCommand { get; }
    public ICommand MoveQuestionUpCommand { get; }
    public ICommand MoveQuestionDownCommand { get; }
    public ICommand DuplicateQuestionCommand { get; }
    public ICommand OpenTrapezaCommand { get; }
    public ICommand OpenHistoryCommand { get; }
    public ICommand OpenCalendarCommand { get; }
    public ICommand LinkGradebookCommand { get; }
    public ICommand UnlinkGradebookCommand { get; }
    public ICommand PushToGradebookCommand { get; }
    public ICommand AddRubricCriterionCommand { get; }
    public ICommand DeleteRubricCriterionCommand { get; }
    public ICommand OpenExamCommand { get; }
    public ICommand OpenExamsFolderCommand { get; }
    public ICommand OpenDataFolderCommand { get; }
    public ICommand CreateBackupCommand { get; }
    public ICommand AddSectionCommand { get; }
    public ICommand DeleteSectionCommand { get; }
    public ICommand AddQuestionCommand { get; }
    public ICommand DeleteQuestionCommand { get; }
    public ICommand AddTrueFalseItemCommand { get; }
    public ICommand DeleteTrueFalseItemCommand { get; }
    public ICommand AddMatchingLeftItemCommand { get; }
    public ICommand DeleteMatchingLeftItemCommand { get; }
    public ICommand AddMatchingRightItemCommand { get; }
    public ICommand DeleteMatchingRightItemCommand { get; }
    public ICommand AddMatchingRelationCommand { get; }
    public ICommand DeleteMatchingRelationCommand { get; }
    public ICommand ShuffleMatchingCommand { get; }
    public ICommand AddFillBlankSentenceCommand { get; }
    public ICommand DeleteFillBlankSentenceCommand { get; }
    public ICommand AddMultipleChoiceOptionCommand { get; }
    public ICommand DeleteMultipleChoiceOptionCommand { get; }
    public ICommand SetCorrectMultipleChoiceOptionCommand { get; }
    public ICommand SelectQuestionCommand { get; }
    public ICommand NewExamCommand { get; }
    public ICommand SchoolSettingsCommand { get; }
    public ICommand SaveAsTemplateCommand { get; }
    public ICommand OpenTemplatesCommand { get; }
    public ICommand SaveQuestionToLibraryCommand { get; }
    public ICommand OpenQuestionLibraryCommand { get; }
    public ICommand AboutCommand { get; }
    public ICommand HelpCommand { get; }

    public event EventHandler? PreviewInvalidated;

    public MainViewModel()
    {
        _appSettingsService = new AppSettingsService(_storage.RootFolder);
        _appSettings = _appSettingsService.Load();

        SaveCommand = new RelayCommand(async _ => await SaveAsync());
        SaveAsCommand = new RelayCommand(async _ => await SaveAsAsync());
        OpenRecentCommand = new RelayCommand(async path => await OpenRecentAsync(path as string));
        ClearRecentCommand = new RelayCommand(_ => ClearRecent());
        MoveSectionUpCommand = new RelayCommand(section => MoveSection(section as ExamSection, -1));
        MoveSectionDownCommand = new RelayCommand(section => MoveSection(section as ExamSection, +1));
        DuplicateSectionCommand = new RelayCommand(section => DuplicateSection(section as ExamSection));
        RenumberSectionCommand = new RelayCommand(section => RenumberSection(section as ExamSection, announce: true));
        MoveQuestionUpCommand = new RelayCommand(question => MoveQuestion(question as ExamQuestion, -1));
        MoveQuestionDownCommand = new RelayCommand(question => MoveQuestion(question as ExamQuestion, +1));
        DuplicateQuestionCommand = new RelayCommand(question => DuplicateQuestion(question as ExamQuestion));
        OpenTrapezaCommand = new RelayCommand(_ => OpenTrapeza());
        OpenHistoryCommand = new RelayCommand(async _ => await OpenHistoryAsync());
        OpenCalendarCommand = new RelayCommand(async _ => await OpenCalendarAsync());
        LinkGradebookCommand = new RelayCommand(_ => LinkGradebook());
        UnlinkGradebookCommand = new RelayCommand(_ => UnlinkGradebook());
        PushToGradebookCommand = new RelayCommand(_ => PushToGradebook());
        AddRubricCriterionCommand = new RelayCommand(_ => AddRubricCriterion());
        DeleteRubricCriterionCommand = new RelayCommand(item => DeleteRubricCriterion(item as RubricCriterion));
        OpenExamCommand = new RelayCommand(async _ => await OpenExamAsync());
        OpenExamsFolderCommand = new RelayCommand(_ => OpenExamsFolder());
        OpenDataFolderCommand = new RelayCommand(_ => OpenDataFolder());
        CreateBackupCommand = new RelayCommand(async _ => await CreateBackupAsync());
        AddSectionCommand = new RelayCommand(_ => AddSection());
        DeleteSectionCommand = new RelayCommand(section => DeleteSection(section as ExamSection));
        AddQuestionCommand = new RelayCommand(section => AddQuestion(section as ExamSection));
        DeleteQuestionCommand = new RelayCommand(question => DeleteQuestion(question as ExamQuestion));
        AddTrueFalseItemCommand = new RelayCommand(_ => AddTrueFalseItem());
        DeleteTrueFalseItemCommand = new RelayCommand(item => DeleteTrueFalseItem(item as TrueFalseItem));
        AddMatchingLeftItemCommand = new RelayCommand(_ => AddMatchingLeftItem());
        DeleteMatchingLeftItemCommand = new RelayCommand(item => DeleteMatchingLeftItem(item as MatchingLeftItem));
        AddMatchingRightItemCommand = new RelayCommand(_ => AddMatchingRightItem());
        DeleteMatchingRightItemCommand = new RelayCommand(item => DeleteMatchingRightItem(item as MatchingRightItem));
        AddMatchingRelationCommand = new RelayCommand(_ => AddMatchingRelation());
        DeleteMatchingRelationCommand = new RelayCommand(item => DeleteMatchingRelation(item as MatchingRelation));
        ShuffleMatchingCommand = new RelayCommand(_ => ShuffleMatching());
        AddFillBlankSentenceCommand = new RelayCommand(_ => AddFillBlankSentence());
        DeleteFillBlankSentenceCommand = new RelayCommand(item => DeleteFillBlankSentence(item as FillBlankSentence));
        AddMultipleChoiceOptionCommand = new RelayCommand(_ => AddMultipleChoiceOption());
        DeleteMultipleChoiceOptionCommand = new RelayCommand(item => DeleteMultipleChoiceOption(item as MultipleChoiceOption));
        SetCorrectMultipleChoiceOptionCommand = new RelayCommand(item => SetCorrectMultipleChoiceOption(item as MultipleChoiceOption));
        SelectQuestionCommand = new RelayCommand(q => SelectQuestion(q as ExamQuestion));
        NewExamCommand = new RelayCommand(_ => CreateNewExam());
        SchoolSettingsCommand = new RelayCommand(async _ => await EditSchoolSettingsAsync());
        SaveAsTemplateCommand = new RelayCommand(async _ => await SaveAsTemplateAsync());
        OpenTemplatesCommand = new RelayCommand(_ => OpenTemplates());
        SaveQuestionToLibraryCommand = new RelayCommand(async question => await SaveQuestionToLibraryAsync(question as ExamQuestion));
        OpenQuestionLibraryCommand = new RelayCommand(_ => OpenQuestionLibrary());
        AboutCommand = new RelayCommand(_ => OpenAbout());
        HelpCommand = new RelayCommand(_ => OpenHelp());

        NormalizeExam(Exam);
        WireExam(Exam);
        SelectedSection = Exam.Sections.FirstOrDefault();
        SelectedQuestion = SelectedSection?.Questions.FirstOrDefault();
        CaptureCleanState();

        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(90) };
        _autosaveTimer.Tick += async (_, _) => await AutosaveAsync();
        _autosaveTimer.Start();

        _ = LoadSchoolAsync();
    }

    private async Task LoadSchoolAsync()
    {
        School = await _storage.LoadSchoolAsync();

        // Από την 1.1.0 το προεπιλεγμένο θέμα είναι σκούρο. Όσοι είχαν μείνει στο παλιό
        // προεπιλεγμένο «Classic Light» μεταφέρονται μία φορά στο Obsidian· μετά επιλέγουν ελεύθερα.
        if (!_appSettings.DarkThemeMigrationDone)
        {
            if (string.Equals(School.ThemeName, "Classic Light", StringComparison.OrdinalIgnoreCase))
                School.ThemeName = ThemeManager.DefaultTheme;
            _appSettings.DarkThemeMigrationDone = true;
            _appSettingsService.Save(_appSettings);
        }

        var savedTheme = Themes.Contains(School.ThemeName) ? School.ThemeName : ThemeManager.DefaultTheme;
        _selectedTheme = string.Empty;
        SelectedTheme = savedTheme;
        StatusMessage = "Έτοιμο";
        InvalidatePreview();
    }

    private async Task SaveThemePreferenceAsync()
    {
        try
        {
            await _storage.SaveSchoolAsync(School);
        }
        catch
        {
            // Η αποτυχία αποθήκευσης προτίμησης δεν πρέπει να διακόψει την εργασία του χρήστη.
        }
    }

    /// <summary>
    /// Αποθήκευση στο αρχείο του διαγωνίσματος. Την πρώτη φορά προτείνεται όνομα στον φάκελο
    /// του σχολικού έτους· μετά το ίδιο αρχείο ενημερώνεται ακόμη κι αν αλλάξει ο τίτλος.
    /// </summary>
    public async Task<bool> SaveAsync()
    {
        var path = CurrentFilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = _storage.GetSuggestedExamPath(Exam, School);
        }
        else if (File.Exists(path) && !_storage.FileBelongsToExam(path, Exam.Id))
        {
            // Το αρχείο αντικαταστάθηκε εξωτερικά από άλλο διαγώνισμα: ρωτάμε πριν γράψουμε από πάνω.
            return await SaveAsAsync();
        }

        return await SaveToPathAsync(path);
    }

    public async Task<bool> SaveAsAsync()
    {
        var suggested = CurrentFilePath ?? _storage.GetSuggestedExamPath(Exam, School);
        var dialog = new SaveFileDialog
        {
            Title = "Αποθήκευση διαγωνίσματος ως",
            Filter = "Αρχεία ExamBuilder GR (*.exam.json)|*.exam.json",
            InitialDirectory = Path.GetDirectoryName(suggested),
            FileName = Path.GetFileName(suggested),
            AddExtension = true,
            OverwritePrompt = true
        };

        if (dialog.ShowDialog(Application.Current.MainWindow) != true) return false;

        var path = dialog.FileName;
        if (!path.EndsWith(".exam.json", StringComparison.OrdinalIgnoreCase))
            path = Path.ChangeExtension(path, null) + ".exam.json";

        // «Αποθήκευση ως» σε άλλο αρχείο = νέο, ανεξάρτητο αντίγραφο του διαγωνίσματος.
        if (!string.IsNullOrWhiteSpace(CurrentFilePath) &&
            !string.Equals(Path.GetFullPath(path), Path.GetFullPath(CurrentFilePath), StringComparison.OrdinalIgnoreCase))
        {
            Exam.Id = Guid.NewGuid();
        }

        return await SaveToPathAsync(path);
    }

    private async Task<bool> SaveToPathAsync(string path)
    {
        try
        {
            await _storage.SaveSchoolAsync(School);
            await _storage.SaveExamToPathAsync(Exam, path);
            CurrentFilePath = path;
            AddToRecent(path);
            CaptureCleanState();
            _storage.ClearRecovery();
            StatusMessage = $"Αποθηκεύτηκε: {path}";
            await SyncWithGradebookAsync();
            SyncSchedule(path);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Σφάλμα αποθήκευσης", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Η αποθήκευση απέτυχε";
            return false;
        }
    }

    private void AddToRecent(string path)
    {
        AppSettingsService.PushRecent(_appSettings, AppPaths.ToStoredPath(path));
        _appSettingsService.Save(_appSettings);
        Raise(nameof(RecentFiles));
    }

    private void ClearRecent()
    {
        _appSettings.RecentFiles.Clear();
        _appSettingsService.Save(_appSettings);
        Raise(nameof(RecentFiles));
        StatusMessage = "Η λίστα πρόσφατων αρχείων καθαρίστηκε";
    }

    private async Task OpenRecentAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!File.Exists(path))
        {
            MessageBox.Show($"Το αρχείο δεν βρέθηκε και αφαιρείται από τα πρόσφατα:\n\n{path}",
                "Πρόσφατα αρχεία", MessageBoxButton.OK, MessageBoxImage.Information);
            _appSettings.RecentFiles.RemoveAll(item => string.Equals(AppPaths.FromStoredPath(item), path, StringComparison.OrdinalIgnoreCase));
            _appSettingsService.Save(_appSettings);
            Raise(nameof(RecentFiles));
            return;
        }

        if (!await ConfirmDiscardChangesAsync()) return;
        await LoadExamFromPathAsync(path);
    }

    /// <summary>Το κλειδί της βάσης του GradeBook από το Teachdock: η σύνδεση με το GradeBook δεν ζητά κωδικό.</summary>
    public void UseTeachdockKey(byte[] key) => GradebookService.TryUseKey(GradebookDbPath, key);

    /// <summary>Ανοίγει διαγώνισμα που ζητήθηκε από έξω (π.χ. από την αναζήτηση του Teachdock).</summary>
    public async Task OpenFileAsync(string path)
    {
        if (CurrentFilePath is not null &&
            string.Equals(Path.GetFullPath(path), Path.GetFullPath(CurrentFilePath), StringComparison.OrdinalIgnoreCase)) return;
        if (!await ConfirmDiscardChangesAsync()) return;
        await LoadExamFromPathAsync(path);
    }

    private async Task LoadExamFromPathAsync(string path)
    {
        try
        {
            var loadedExam = await _storage.LoadExamAsync(path);
            Exam = loadedExam;
            SelectedSection = Exam.Sections.FirstOrDefault();
            SelectedQuestion = SelectedSection?.Questions.FirstOrDefault();
            RefreshTotals();
            CurrentFilePath = path;
            AddToRecent(path);
            CaptureCleanState();
            _storage.ClearRecovery();
            StatusMessage = $"Άνοιξε: {path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Σφάλμα ανοίγματος", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Το αρχείο δεν άνοιξε";
        }
    }

    /// <summary>
    /// Αυτόματη αποθήκευση ανάκτησης κάθε 90 δευτερόλεπτα όταν υπάρχουν αλλαγές.
    /// Δεν αγγίζει το κανονικό αρχείο· γράφει μόνο στον φάκελο «Ανάκτηση».
    /// </summary>
    private async Task AutosaveAsync()
    {
        if (_autosaveRunning || !IsDirty) return;
        _autosaveRunning = true;
        try
        {
            await _storage.WriteRecoveryAsync(Exam, CurrentFilePath);
        }
        catch
        {
            // Η αυτόματη αποθήκευση είναι δίχτυ ασφαλείας· δεν διακόπτει ποτέ την εργασία.
        }
        finally
        {
            _autosaveRunning = false;
        }
    }

    /// <summary>
    /// Καλείται στην εκκίνηση: αν η εφαρμογή έκλεισε απότομα, προτείνει ανάκτηση της εργασίας.
    /// </summary>
    public async Task CheckRecoveryAsync()
    {
        var recovery = await _storage.TryReadRecoveryAsync();
        if (recovery is null) return;

        var (exam, info) = recovery.Value;
        var source = string.IsNullOrWhiteSpace(info.OriginalPath)
            ? "νέο, μη αποθηκευμένο διαγώνισμα"
            : Path.GetFileName(info.OriginalPath);

        var answer = MessageBox.Show(
            $"Βρέθηκε εργασία που δεν είχε αποθηκευτεί ({source}, {info.SavedAt:dd/MM/yyyy HH:mm}).\n\n" +
            "Πιθανότατα η εφαρμογή έκλεισε απότομα. Να ανακτηθεί;",
            "Ανάκτηση εργασίας", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes)
        {
            _storage.ClearRecovery();
            return;
        }

        Exam = exam;
        SelectedSection = Exam.Sections.FirstOrDefault();
        SelectedQuestion = SelectedSection?.Questions.FirstOrDefault();
        RefreshTotals();
        CurrentFilePath = string.IsNullOrWhiteSpace(info.OriginalPath) ? null : info.OriginalPath;
        CaptureCleanState();
        IsDirty = true;
        StatusMessage = "Η εργασία ανακτήθηκε. Πάτησε Αποθήκευση για να κρατηθεί.";
    }

    /// <summary>
    /// Κλείσιμο χωρίς αποθήκευση με επιλογή του χρήστη: δεν χρειάζεται πλέον αρχείο ανάκτησης.
    /// </summary>
    public void DiscardRecovery()
    {
        _autosaveTimer.Stop();
        _storage.ClearRecovery();
    }

    private async Task OpenExamAsync()
    {
        if (!await ConfirmDiscardChangesAsync()) return;

        var dialog = new OpenFileDialog
        {
            Title = "Άνοιγμα διαγωνίσματος",
            Filter = "Αρχεία ExamBuilder GR (*.exam.json)|*.exam.json|Αρχεία JSON (*.json)|*.json|Όλα τα αρχεία (*.*)|*.*",
            InitialDirectory = CurrentFilePath is not null ? Path.GetDirectoryName(CurrentFilePath) : _storage.ExamsFolder,
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(Application.Current.MainWindow) != true) return;
        await LoadExamFromPathAsync(dialog.FileName);
    }

    private void OpenExamsFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_storage.ExamsFolder}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Άνοιγμα φακέλου", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenDataFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_storage.RootFolder}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Άνοιγμα φακέλου δεδομένων", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task CreateBackupAsync()
    {
        if (IsDirty)
        {
            var saveFirst = MessageBox.Show(
                "Υπάρχουν μη αποθηκευμένες αλλαγές. Να αποθηκευτεί πρώτα το διαγώνισμα ώστε να συμπεριληφθεί στο αντίγραφο ασφαλείας;",
                "Δημιουργία αντιγράφου ασφαλείας",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (saveFirst == MessageBoxResult.Cancel) return;
            if (saveFirst == MessageBoxResult.Yes && !await SaveAsync()) return;
        }

        try
        {
            await _storage.SaveSchoolAsync(School);
            var path = await _storage.CreateBackupAsync();
            StatusMessage = $"Δημιουργήθηκε αντίγραφο ασφαλείας: {path}";
            MessageBox.Show($"Το αντίγραφο ασφαλείας δημιουργήθηκε επιτυχώς:\n\n{path}",
                "Αντίγραφο ασφαλείας", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Αντίγραφο ασφαλείας", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Η δημιουργία αντιγράφου ασφαλείας απέτυχε";
        }
    }

    private async void CreateNewExam()
    {
        if (!await ConfirmDiscardChangesAsync()) return;

        var dialog = new NewExamWindow { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true || dialog.CreatedExam is null) return;

        Exam = dialog.CreatedExam;
        CurrentFilePath = null;
        SelectedSection = Exam.Sections.FirstOrDefault();
        SelectedQuestion = SelectedSection?.Questions.FirstOrDefault();
        WorkspaceTabIndex = 0;
        RefreshTotals();
        IsDirty = true;
        StatusMessage = "Δημιουργήθηκε νέο διαγώνισμα";
    }

    private async Task SaveAsTemplateAsync()
    {
        var dialog = new TemplateNameWindow(Exam.Title)
        {
            Owner = Application.Current.MainWindow
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            var path = await _templateService.SaveTemplateAsync(dialog.TemplateName, dialog.Description, Exam);
            StatusMessage = $"Το πρότυπο αποθηκεύτηκε: {path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Αποθήκευση προτύπου", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Η αποθήκευση του προτύπου απέτυχε";
        }
    }

    private async void OpenTemplates()
    {
        try
        {
            var dialog = new TemplatesWindow(_templateService)
            {
                Owner = Application.Current.MainWindow
            };

            if (dialog.ShowDialog() != true || dialog.CreatedExam is null) return;
            if (!await ConfirmDiscardChangesAsync()) return;

            Exam = dialog.CreatedExam;
            CurrentFilePath = null;
            SelectedSection = Exam.Sections.FirstOrDefault();
            SelectedQuestion = SelectedSection?.Questions.FirstOrDefault();
            RefreshTotals();
            IsDirty = true;
            StatusMessage = "Δημιουργήθηκε νέο διαγώνισμα από πρότυπο";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Πρότυπα", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Τα πρότυπα δεν άνοιξαν";
        }
    }

    private async Task SaveQuestionToLibraryAsync(ExamQuestion? requested)
    {
        var question = requested ?? SelectedQuestion;
        if (question is null)
        {
            MessageBox.Show("Επίλεξε πρώτα μία ερώτηση.", "Βιβλιοθήκη ερωτήσεων",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var section = Exam.Sections.FirstOrDefault(item => item.Questions.Contains(question));
            var entry = await _questionBankService.SaveQuestionAsync(
                question,
                Exam.Subject,
                Exam.Grade,
                section?.Title ?? string.Empty);

            StatusMessage = $"Η ερώτηση αποθηκεύτηκε στη βιβλιοθήκη: {entry.Title}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Αποθήκευση ερώτησης",
                MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Η αποθήκευση στη βιβλιοθήκη απέτυχε";
        }
    }

    private void OpenQuestionLibrary()
    {
        try
        {
            var dialog = new QuestionLibraryWindow(_questionBankService)
            {
                Owner = Application.Current.MainWindow
            };

            if (dialog.ShowDialog() != true || dialog.SelectedQuestion is null) return;

            var section = SelectedSection ?? Exam.Sections.FirstOrDefault();
            if (section is null)
            {
                AddSection();
                section = SelectedSection;
            }

            if (section is null) return;

            var question = dialog.SelectedQuestion;
            var prefix = GetSectionPrefix(section);
            question.Code = $"{prefix}{section.Questions.Count + 1}";
            section.Questions.Add(question);
            SelectedSection = section;
            SelectedQuestion = question;
            RefreshTotals();
            StatusMessage = $"Η ερώτηση {question.Code} προστέθηκε από τη βιβλιοθήκη";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Βιβλιοθήκη ερωτήσεων",
                MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Η βιβλιοθήκη ερωτήσεων δεν άνοιξε";
        }
    }

    // ------------------------------------------------------------------ ιστορικό

    private async Task OpenHistoryAsync()
    {
        var dialog = new HistoryWindow(_storage.ExamsFolder, RecentFiles) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true || dialog.SelectedFile is null) return;
        if (CurrentFilePath is not null &&
            string.Equals(Path.GetFullPath(dialog.SelectedFile), Path.GetFullPath(CurrentFilePath), StringComparison.OrdinalIgnoreCase))
            return;
        if (!await ConfirmDiscardChangesAsync()) return;
        await LoadExamFromPathAsync(dialog.SelectedFile);
    }

    // ------------------------------------------------------------------ ημερολόγιο

    private async Task OpenCalendarAsync()
    {
        var dialog = new CalendarWindow(Exam, CurrentFilePath, GradebookDbPath) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true || dialog.ExamToOpen is not { } path) return;
        if (CurrentFilePath is not null &&
            string.Equals(Path.GetFullPath(path), Path.GetFullPath(CurrentFilePath), StringComparison.OrdinalIgnoreCase))
            return;
        if (!await ConfirmDiscardChangesAsync()) return;
        await LoadExamFromPathAsync(path);
    }

    /// <summary>
    /// Αν το διαγώνισμα είναι στο ημερολόγιο και άλλαξε η ημερομηνία του, καταγράφεται ως μετάθεση
    /// και μετακινούνται οι υπενθυμίσεις (και τα ραντεβού του Outlook).
    /// </summary>
    private void SyncSchedule(string path)
    {
        try
        {
            var data = ScheduleService.Load();
            var entry = data.Entries.FirstOrDefault(e => e.ExamId == Exam.Id);
            if (entry is null) return;

            var stored = AppPaths.ToStoredPath(path);
            var date = (Exam.IsProject && Exam.ProjectDueDate is DateTime due ? due : Exam.ExamDate).Date;
            var moved = entry.Date != date;
            if (!moved && entry.ExamFilePath == stored) return;

            entry.ExamFilePath = stored;
            if (moved)
            {
                entry.History.Add($"{entry.Date.ToString("d/M/yyyy", ScheduleService.Greek)} → {date.ToString("d/M/yyyy", ScheduleService.Greek)}" +
                                  $" · από το διαγώνισμα (αλλαγή {DateTime.Now.ToString("d/M", ScheduleService.Greek)})");
                entry.Date = date;
                if (!entry.NotifyByManual) entry.NotifyBy = ScheduleService.DefaultNotifyBy(date, data.Settings);
                entry.Revision++;
                if (data.Settings.OutlookSync && OutlookCalendarService.IsClassicOutlookInstalled)
                {
                    try { OutlookCalendarService.Sync(entry, data.Settings); }
                    catch { /* το ημερολόγιο της εφαρμογής ενημερώνεται έτσι κι αλλιώς */ }
                }
            }
            ScheduleService.Save(data);
            if (moved)
                StatusMessage += $" · Μετατέθηκε και στο ημερολόγιο ({date.ToString("d/M/yyyy", ScheduleService.Greek)}).";
        }
        catch (Exception ex)
        {
            StatusMessage += $" · Το ημερολόγιο δεν ενημερώθηκε: {ex.Message}";
        }
    }

    // ------------------------------------------------------------------ GradeBook GR

    private void LinkGradebook()
    {
        var dialog = new GradebookPickerWindow(GradebookDbPath, Exam.Gradebook) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;

        // Αν ο χρήστης διάλεξε άλλη βάση, τη θυμόμαστε.
        if (!string.Equals(dialog.DatabasePath, GradebookService.DefaultDatabasePath, StringComparison.OrdinalIgnoreCase))
            _appSettings.GradebookDbPath = dialog.DatabasePath;
        else
            _appSettings.GradebookDbPath = null;
        _appSettingsService.Save(_appSettings);

        var link = dialog.Result;
        // Η ίδια ανάθεση/τετράμηνο κρατά την ήδη δημιουργημένη αξιολόγηση.
        if (Exam.Gradebook is { } previous && previous.TeachingId == link.TeachingId && previous.TermId == link.TermId)
        {
            link.AssessmentId = previous.AssessmentId;
            link.CriterionName = previous.CriterionName;
        }
        Exam.Gradebook = link;

        if (dialog.FillExamFields)
        {
            Exam.Subject = link.CourseName;
            if (!string.IsNullOrWhiteSpace(link.GradeLevelName)) Exam.Grade = link.GradeLevelName;
            Exam.ClassSection = link.SectionName;
        }

        StatusMessage = $"Συνδέθηκε με το GradeBook: {link.Summary}";
    }

    private void UnlinkGradebook()
    {
        if (Exam.Gradebook is null) return;
        var answer = MessageBox.Show(
            "Να αφαιρεθεί η σύνδεση με το GradeBook; Ό,τι υπάρχει ήδη στο GradeBook δεν σβήνεται.",
            "GradeBook GR", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        Exam.Gradebook = null;
        StatusMessage = "Η σύνδεση με το GradeBook αφαιρέθηκε";
    }

    private void PushToGradebook()
    {
        if (Exam.Gradebook is null)
        {
            LinkGradebook();
            if (Exam.Gradebook is null) return;
        }

        if (Exam.Kind == AssessmentKind.FinalExam)
        {
            MessageBox.Show(
                "Η γραπτή εξέταση (προαγωγικές/απολυτήριες) καταχωρίζεται στο GradeBook στη στήλη «Γραπτά» του ετήσιου βαθμού, όχι ως αξιολόγηση τετραμήνου.",
                "GradeBook GR", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var link = Exam.Gradebook!;
        if (!GradebookPasswordWindow.EnsureUnlocked(GradebookDbPath, Application.Current.MainWindow)) return;
        try
        {
            if (link.AssessmentId is int existing && GradebookService.AssessmentExists(GradebookDbPath, existing))
            {
                MessageBox.Show("Αυτή η αξιολόγηση υπάρχει ήδη στο GradeBook.", "GradeBook GR",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "GradeBook GR", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var date = Exam.IsProject && Exam.ProjectDueDate is DateTime due ? due : Exam.ExamDate;
        var dialog = new GradebookPushWindow(GradebookDbPath, link, Exam.Title, date, Exam.Kind)
        {
            Owner = Application.Current.MainWindow
        };
        if (dialog.ShowDialog() != true || dialog.AssessmentId is null) return;

        Exam.Gradebook = new GradebookLink
        {
            SchoolId = link.SchoolId, SchoolName = link.SchoolName, YearId = link.YearId, YearLabel = link.YearLabel,
            TermId = link.TermId, TermNumber = link.TermNumber, TeachingId = link.TeachingId,
            CourseId = link.CourseId, CourseName = link.CourseName, SectionId = link.SectionId,
            SectionName = link.SectionName, GradeLevelName = link.GradeLevelName,
            AssessmentId = dialog.AssessmentId, CriterionName = dialog.CriterionName
        };
        StatusMessage = $"Προστέθηκε στο GradeBook (κριτήριο «{dialog.CriterionName}»). Αντίγραφο ασφαλείας: {dialog.BackupPath}";
        _ = SaveAsync();
    }

    /// <summary>
    /// Μετά από κάθε αποθήκευση συνδεδεμένου διαγωνίσματος: αν δεν υπάρχει ακόμη στο GradeBook, προστίθεται
    /// αυτόματα ως αξιολόγηση στο κατάλληλο κριτήριο (Διαγώνισμα/Τεστ/Εργασία). Αν υπάρχει, ενημερώνονται
    /// ο τίτλος και η ημερομηνία. Ο κωδικός της βάσης ζητείται μία φορά ανά εκκίνηση.
    /// </summary>
    private async Task SyncWithGradebookAsync()
    {
        var link = Exam.Gradebook;
        if (link is null || link.TermId is not int termId || Exam.Kind == AssessmentKind.FinalExam) return;

        var db = GradebookDbPath;
        var date = Exam.IsProject && Exam.ProjectDueDate is DateTime due ? due : Exam.ExamDate;
        try
        {
            if (!GradebookService.IsUnlocked(db))
            {
                if (_gradebookPasswordDeclined ||
                    !GradebookPasswordWindow.EnsureUnlocked(db, Application.Current.MainWindow))
                {
                    _gradebookPasswordDeclined = true;
                    StatusMessage += " · Το GradeBook δεν ενημερώθηκε (χρειάζεται ο κωδικός του).";
                    return;
                }
            }

            if (link.AssessmentId is int id && GradebookService.AssessmentExists(db, id))
            {
                if (GradebookService.UpdateAssessment(db, id, Exam.Title, date))
                    StatusMessage += " · Ενημερώθηκε και στο GradeBook.";
                return;
            }

            var criterion = GradebookService.SuggestCriterion(GradebookService.LoadCriteria(db, link.TeachingId, termId), Exam.Kind);
            if (criterion is null)
            {
                // Δεν υπάρχει κριτήριο με προφανές όνομα: ρωτάμε μία φορά ανά διαγώνισμα σε ποιο θα μπει.
                if (_criterionChoiceDeclined.Add(Exam.Id)) PushToGradebook();
                return;
            }

            var (newId, _) = GradebookService.AddAssessment(db, criterion.Id, Exam.Title, date, 1m);
            Exam.Gradebook = new GradebookLink
            {
                SchoolId = link.SchoolId, SchoolName = link.SchoolName, YearId = link.YearId, YearLabel = link.YearLabel,
                TermId = link.TermId, TermNumber = link.TermNumber, TeachingId = link.TeachingId,
                CourseId = link.CourseId, CourseName = link.CourseName, SectionId = link.SectionId,
                SectionName = link.SectionName, GradeLevelName = link.GradeLevelName,
                AssessmentId = newId, CriterionName = criterion.Name
            };

            // Ξανά αποθήκευση ώστε το αρχείο να θυμάται την αξιολόγηση του GradeBook.
            if (CurrentFilePath is not null)
            {
                await _storage.SaveExamToPathAsync(Exam, CurrentFilePath);
                CaptureCleanState();
            }
            StatusMessage = $"Αποθηκεύτηκε και καταχωρίστηκε στο GradeBook: {link.CourseName} · {link.SectionName}, κριτήριο «{criterion.Name}». " +
                            "Αν το GradeBook είναι ανοιχτό, άνοιξε ξανά το βαθμολόγιο για να τη δεις.";
        }
        catch (Exception ex)
        {
            StatusMessage += $" · Το GradeBook δεν ενημερώθηκε: {ex.Message}";
        }
    }

    // ------------------------------------------------------------------ εργασία τετραμήνου

    private void AddRubricCriterion()
    {
        Exam.Rubric.Add(new RubricCriterion { Name = $"Κριτήριο {Exam.Rubric.Count + 1}", Points = 0 });
        StatusMessage = "Προστέθηκε κριτήριο αξιολόγησης";
    }

    private void DeleteRubricCriterion(RubricCriterion? criterion)
    {
        if (criterion is null) return;
        Exam.Rubric.Remove(criterion);
        StatusMessage = "Το κριτήριο αφαιρέθηκε";
    }

    /// <summary>Όταν διαλέγεται «Εργασία τετραμήνου» για πρώτη φορά, μπαίνει μια τυπική ρουμπρίκα στην κλίμακα.</summary>
    private void EnsureProjectDefaults()
    {
        if (!Exam.IsProject) return;

        if (Exam.Rubric.Count == 0)
        {
            var scale = Exam.MaxPoints;
            (string Name, string Description, decimal Share)[] defaults =
            [
                ("Περιεχόμενο και ακρίβεια", "Πληρότητα, ορθότητα και κατανόηση του θέματος", 0.40m),
                ("Δομή και οργάνωση", "Λογική σειρά, σαφής δομή, πηγές", 0.20m),
                ("Πρωτοτυπία και κριτική σκέψη", "Προσωπική επεξεργασία, παραδείγματα, συμπεράσματα", 0.20m),
                ("Παρουσίαση και συνέπεια", "Εμφάνιση, γλώσσα, τήρηση προθεσμίας", 0.20m)
            ];
            foreach (var item in defaults)
                Exam.Rubric.Add(new RubricCriterion { Name = item.Name, Description = item.Description, Points = Math.Round(scale * item.Share, 1) });
        }

        if (Exam.ProjectDueDate is null) Exam.ProjectDueDate = Exam.ExamDate.AddDays(21);
        if (Exam.Instructions.Contains("Να απαντήσετε σε όλα τα θέματα", StringComparison.Ordinal))
            Exam.Instructions = "Η εργασία είναι ατομική. Να αναφέρεις στο τέλος τις πηγές που χρησιμοποίησες.";
        if (Exam.Title.Contains("Διαγώνισμα", StringComparison.CurrentCultureIgnoreCase))
            Exam.Title = Exam.Title.Replace("Διαγώνισμα", "Εργασία", StringComparison.CurrentCultureIgnoreCase);
        if (Exam.GroupCount > 1) Exam.GroupCount = 1;
        if (WorkspaceTabIndex != 0) WorkspaceTabIndex = 0;
    }

    private void OpenTrapeza()
    {
        var dialog = new TrapezaWindow(this) { Owner = Application.Current.MainWindow };
        dialog.ShowDialog();
    }

    public (int? TypeId, int? ClassId, int? LessonId) TrapezaLastSelection
    {
        get => (_appSettings.TrapezaTypeId, _appSettings.TrapezaClassId, _appSettings.TrapezaLessonId);
        set
        {
            _appSettings.TrapezaTypeId = value.TypeId;
            _appSettings.TrapezaClassId = value.ClassId;
            _appSettings.TrapezaLessonId = value.LessonId;
            _appSettingsService.Save(_appSettings);
        }
    }

    public string? SelectedSectionTitle => SelectedSection?.Title;

    /// <summary>
    /// Περνά στο διαγώνισμα ένα θέμα της Τράπεζας: ως νέο θέμα (με την κεντρική εκφώνηση)
    /// ή στο τέλος του επιλεγμένου θέματος. Επιστρέφει μήνυμα για τη γραμμή κατάστασης.
    /// </summary>
    public string AddFromTrapeza(TrapezaImportResult import, bool asNewSection)
    {
        if (import.Questions.Count == 0) return "Δεν βρέθηκε περιεχόμενο για να περάσει.";

        ExamSection section;
        if (asNewSection || SelectedSection is null)
        {
            var index = Exam.Sections.Count;
            var letter = index < GreekLetters.Length ? GreekLetters[index] : (index + 1).ToString();
            section = new ExamSection { Title = $"ΘΕΜΑ {letter}", IntroText = import.IntroText };
            foreach (var image in import.IntroImages) section.Images.Add(image);
            Exam.Sections.Add(section);
        }
        else
        {
            section = SelectedSection;
            if (!string.IsNullOrWhiteSpace(import.IntroText))
                section.IntroText = string.IsNullOrWhiteSpace(section.IntroText)
                    ? import.IntroText
                    : section.IntroText.TrimEnd() + "\n\n" + import.IntroText;
            foreach (var image in import.IntroImages) section.Images.Add(image);
        }

        var prefix = GetSectionPrefix(section);
        foreach (var question in import.Questions)
        {
            question.Code = $"{prefix}{section.Questions.Count + 1}";
            section.Questions.Add(question);
        }

        SelectedSection = section;
        SelectedQuestion = import.Questions[0];
        WorkspaceTabIndex = 1;
        RefreshTotals();

        var message = $"Πέρασε το θέμα {import.ItemId} της Τράπεζας στο {section.Title} " +
                      $"({import.Questions.Count} υποερωτήματα, {PointsFormat.Format(import.TotalPoints)} μονάδες).";
        StatusMessage = message;
        return message;
    }

    private static void OpenAbout()
    {
        var dialog = new AboutWindow
        {
            Owner = Application.Current.MainWindow
        };
        dialog.ShowDialog();
    }

    private static void OpenHelp()
    {
        var dialog = new HelpWindow
        {
            Owner = Application.Current.MainWindow
        };
        dialog.ShowDialog();
    }

    private async Task EditSchoolSettingsAsync()
    {
        var dialog = new SchoolSettingsWindow(School) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) return;

        School = dialog.Profile;
        SelectedTheme = School.ThemeName;
        await _storage.SaveSchoolAsync(School);
        StatusMessage = "Οι ρυθμίσεις σχολείου αποθηκεύτηκαν";
        InvalidatePreview();
    }

    private void AddSection()
    {
        var index = Exam.Sections.Count;
        var letter = index < GreekLetters.Length ? GreekLetters[index] : (index + 1).ToString();
        var section = new ExamSection { Title = $"ΘΕΜΑ {letter}" };
        section.Questions.Add(new ExamQuestion
        {
            Code = $"{letter}1",
            Text = "Νέα ερώτηση",
            Points = 0,
            AnswerLines = 6
        });

        Exam.Sections.Add(section);
        SelectedSection = section;
        SelectedQuestion = section.Questions[0];
        WorkspaceTabIndex = 1;
        RefreshTotals();
        StatusMessage = $"Προστέθηκε το {section.Title}";
    }

    private void DeleteSection(ExamSection? section)
    {
        if (section is null) return;

        var answer = MessageBox.Show($"Να διαγραφεί το {section.Title} μαζί με όλες τις ερωτήσεις του;",
            "Διαγραφή θέματος", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        var wasSelected = ReferenceEquals(section, SelectedSection) ||
                          (SelectedQuestion is not null && section.Questions.Contains(SelectedQuestion));
        Exam.Sections.Remove(section);

        if (wasSelected)
        {
            SelectedSection = Exam.Sections.FirstOrDefault();
            SelectedQuestion = SelectedSection?.Questions.FirstOrDefault();
        }

        RefreshTotals();
        StatusMessage = "Το θέμα διαγράφηκε";
    }

    private void AddQuestion(ExamSection? requestedSection)
    {
        var section = requestedSection ?? SelectedSection ?? Exam.Sections.FirstOrDefault();
        if (section is null)
        {
            AddSection();
            return;
        }

        var prefix = GetSectionPrefix(section);
        var question = new ExamQuestion
        {
            Code = $"{prefix}{section.Questions.Count + 1}",
            Text = "Νέα ερώτηση",
            Points = 0,
            AnswerLines = 6
        };

        section.Questions.Add(question);
        SelectedSection = section;
        SelectedQuestion = question;
        WorkspaceTabIndex = 1;
        RefreshTotals();
        StatusMessage = $"Προστέθηκε η ερώτηση {question.Code}";
    }

    private void AddTrueFalseItem()
    {
        if (SelectedQuestion is null) return;
        SelectedQuestion.TrueFalseItems.Add(new TrueFalseItem
        {
            Statement = $"Πρόταση {SelectedQuestion.TrueFalseItems.Count + 1}",
            IsTrue = true
        });
        StatusMessage = "Προστέθηκε πρόταση Σωστού / Λάθους";
    }

    private void DeleteTrueFalseItem(TrueFalseItem? item)
    {
        if (SelectedQuestion is null || item is null) return;
        SelectedQuestion.TrueFalseItems.Remove(item);
        StatusMessage = "Η πρόταση αφαιρέθηκε";
    }

    private void AddMatchingLeftItem()
    {
        if (SelectedQuestion is null) return;
        SelectedQuestion.MatchingLeftItems.Add(new MatchingLeftItem
        {
            Text = $"Στοιχείο Α{SelectedQuestion.MatchingLeftItems.Count + 1}"
        });
        StatusMessage = "Προστέθηκε στοιχείο στη Στήλη Α";
    }

    private void DeleteMatchingLeftItem(MatchingLeftItem? item)
    {
        if (SelectedQuestion is null || item is null) return;
        var relations = SelectedQuestion.MatchingRelations
            .Where(relation => relation.LeftItemId == item.Id)
            .ToList();
        foreach (var relation in relations) SelectedQuestion.MatchingRelations.Remove(relation);
        SelectedQuestion.MatchingLeftItems.Remove(item);
        StatusMessage = "Το στοιχείο της Στήλης Α αφαιρέθηκε μαζί με τις σχέσεις του";
    }

    private void AddMatchingRightItem()
    {
        if (SelectedQuestion is null) return;
        SelectedQuestion.MatchingRightItems.Add(new MatchingRightItem
        {
            Text = $"Στοιχείο Β{SelectedQuestion.MatchingRightItems.Count + 1}"
        });
        StatusMessage = "Προστέθηκε στοιχείο στη Στήλη Β";
    }

    private void DeleteMatchingRightItem(MatchingRightItem? item)
    {
        if (SelectedQuestion is null || item is null) return;
        var relations = SelectedQuestion.MatchingRelations
            .Where(relation => relation.RightItemId == item.Id)
            .ToList();
        foreach (var relation in relations) SelectedQuestion.MatchingRelations.Remove(relation);
        SelectedQuestion.MatchingRightItems.Remove(item);
        StatusMessage = "Το στοιχείο της Στήλης Β αφαιρέθηκε μαζί με τις σχέσεις του";
    }

    private void AddMatchingRelation()
    {
        if (SelectedQuestion is null) return;
        if (SelectedQuestion.MatchingLeftItems.Count == 0 || SelectedQuestion.MatchingRightItems.Count == 0)
        {
            StatusMessage = "Πρόσθεσε πρώτα στοιχεία και στις δύο στήλες";
            return;
        }

        var leftId = SelectedQuestion.MatchingLeftItems[0].Id;
        var rightId = SelectedQuestion.MatchingRightItems[0].Id;
        SelectedQuestion.MatchingRelations.Add(new MatchingRelation
        {
            LeftItemId = leftId,
            RightItemId = rightId
        });
        StatusMessage = "Προστέθηκε σωστή σχέση αντιστοίχισης";
    }

    private void DeleteMatchingRelation(MatchingRelation? relation)
    {
        if (SelectedQuestion is null || relation is null) return;
        SelectedQuestion.MatchingRelations.Remove(relation);
        StatusMessage = "Η σχέση αντιστοίχισης αφαιρέθηκε";
    }

    private void ShuffleMatching()
    {
        if (SelectedQuestion is null) return;
        SelectedQuestion.MatchingShuffleSeed = Random.Shared.Next(1, int.MaxValue);
        StatusMessage = "Δημιουργήθηκε νέα τυχαία διάταξη για τις δύο στήλες";
    }

    private void AddFillBlankSentence()
    {
        if (SelectedQuestion is null) return;
        SelectedQuestion.FillBlankSentences.Add(new FillBlankSentence
        {
            MarkedText = $"Νέα πρόταση {SelectedQuestion.FillBlankSentences.Count + 1}"
        });
        StatusMessage = "Προστέθηκε πρόταση συμπλήρωσης κενού";
    }

    private void DeleteFillBlankSentence(FillBlankSentence? sentence)
    {
        if (SelectedQuestion is null || sentence is null) return;
        SelectedQuestion.FillBlankSentences.Remove(sentence);
        StatusMessage = "Η πρόταση συμπλήρωσης κενού αφαιρέθηκε";
    }

    private void AddMultipleChoiceOption()
    {
        if (SelectedQuestion is null) return;

        SelectedQuestion.MultipleChoiceOptions.Add(new MultipleChoiceOption
        {
            Text = $"Επιλογή {SelectedQuestion.MultipleChoiceOptions.Count + 1}",
            IsCorrect = SelectedQuestion.MultipleChoiceOptions.Count == 0
        });

        StatusMessage = "Προστέθηκε επιλογή πολλαπλής επιλογής";
    }

    private void DeleteMultipleChoiceOption(MultipleChoiceOption? option)
    {
        if (SelectedQuestion is null || option is null) return;

        var wasCorrect = option.IsCorrect;
        SelectedQuestion.MultipleChoiceOptions.Remove(option);

        if (wasCorrect && SelectedQuestion.MultipleChoiceOptions.Count > 0)
            SetCorrectMultipleChoiceOption(SelectedQuestion.MultipleChoiceOptions[0]);

        StatusMessage = "Η επιλογή αφαιρέθηκε";
    }

    private void SetCorrectMultipleChoiceOption(MultipleChoiceOption? selectedOption)
    {
        if (SelectedQuestion is null || selectedOption is null) return;

        foreach (var option in SelectedQuestion.MultipleChoiceOptions)
            option.IsCorrect = ReferenceEquals(option, selectedOption);

        StatusMessage = "Ορίστηκε η σωστή απάντηση πολλαπλής επιλογής";
    }

    private void DeleteQuestion(ExamQuestion? requested)
    {
        var question = requested ?? SelectedQuestion;
        if (question is null) return;

        var section = FindSection(question);
        if (section is null) return;

        var answer = MessageBox.Show($"Να διαγραφεί το υποερώτημα {question.Code};",
            "Διαγραφή υποερωτήματος", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        var index = section.Questions.IndexOf(question);
        var wasSelected = ReferenceEquals(question, SelectedQuestion);
        var codesWereSequential = HasSequentialCodes(section);
        section.Questions.Remove(question);
        if (codesWereSequential) RenumberSection(section, announce: false);

        if (wasSelected)
        {
            SelectedSection = section;
            SelectedQuestion = section.Questions.Count == 0
                ? null
                : section.Questions[Math.Min(index, section.Questions.Count - 1)];
        }

        RefreshTotals();
        StatusMessage = $"Το υποερώτημα {question.Code} διαγράφηκε";
    }

    private ExamSection? FindSection(ExamQuestion question) =>
        Exam.Sections.FirstOrDefault(s => s.Questions.Contains(question));

    private void MoveSection(ExamSection? section, int direction)
    {
        if (section is null) return;
        var index = Exam.Sections.IndexOf(section);
        var target = index + direction;
        if (index < 0 || target < 0 || target >= Exam.Sections.Count) return;

        Exam.Sections.Move(index, target);
        StatusMessage = $"Το {section.Title} μετακινήθηκε {(direction < 0 ? "πάνω" : "κάτω")}";
    }

    private void DuplicateSection(ExamSection? section)
    {
        if (section is null) return;

        var copy = CloneViaJson(section);
        copy.Title = $"{section.Title} (αντίγραφο)";
        Exam.Sections.Insert(Exam.Sections.IndexOf(section) + 1, copy);
        SelectedSection = copy;
        SelectedQuestion = copy.Questions.FirstOrDefault();
        WorkspaceTabIndex = 1;
        RefreshTotals();
        StatusMessage = $"Δημιουργήθηκε αντίγραφο του {section.Title}. Έλεγξε τις μονάδες.";
    }

    private void MoveQuestion(ExamQuestion? requested, int direction)
    {
        var question = requested ?? SelectedQuestion;
        if (question is null) return;
        var section = FindSection(question);
        if (section is null) return;

        var index = section.Questions.IndexOf(question);
        var target = index + direction;
        if (target < 0 || target >= section.Questions.Count) return;

        var codesWereSequential = HasSequentialCodes(section);
        section.Questions.Move(index, target);
        if (codesWereSequential) RenumberSection(section, announce: false);
        SelectedQuestion = question;
        StatusMessage = $"Το υποερώτημα μετακινήθηκε {(direction < 0 ? "πάνω" : "κάτω")} ({question.Code})";
    }

    private void DuplicateQuestion(ExamQuestion? requested)
    {
        var question = requested ?? SelectedQuestion;
        if (question is null) return;
        var section = FindSection(question);
        if (section is null) return;

        var copy = CloneViaJson(question);
        var codesWereSequential = HasSequentialCodes(section);
        section.Questions.Insert(section.Questions.IndexOf(question) + 1, copy);
        if (codesWereSequential) RenumberSection(section, announce: false);
        else copy.Code = $"{question.Code}′";

        SelectedSection = section;
        SelectedQuestion = copy;
        WorkspaceTabIndex = 1;
        RefreshTotals();
        StatusMessage = $"Δημιουργήθηκε αντίγραφο ως {copy.Code}. Έλεγξε τις μονάδες.";
    }

    /// <summary>
    /// Αναριθμεί τα υποερωτήματα σε Α1, Α2, Α3… Μετά από μετακίνηση/αντιγραφή/διαγραφή
    /// καλείται μόνο αν οι κωδικοί ήταν ήδη διαδοχικοί, ώστε να μη χαλάσουν προσαρμοσμένοι
    /// κωδικοί (π.χ. «Α1α»). Από το μενού του θέματος γίνεται πάντα.
    /// </summary>
    private void RenumberSection(ExamSection? section, bool announce)
    {
        if (section is null) return;

        var prefix = GetSectionPrefix(section);
        for (var i = 0; i < section.Questions.Count; i++)
            section.Questions[i].Code = $"{prefix}{i + 1}";

        if (announce) StatusMessage = $"Αναριθμήθηκαν τα υποερωτήματα του {section.Title}";
    }

    private static bool HasSequentialCodes(ExamSection section)
    {
        var prefix = GetSectionPrefix(section);
        var numbers = new List<int>();
        foreach (var question in section.Questions)
        {
            var code = question.Code?.Trim() ?? string.Empty;
            if (!code.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase)) return false;
            if (!int.TryParse(code[prefix.Length..], out var number)) return false;
            numbers.Add(number);
        }

        for (var i = 0; i < numbers.Count; i++)
            if (numbers[i] != i + 1) return false;
        return true;
    }

    private static T CloneViaJson<T>(T source)
    {
        var json = JsonSerializer.Serialize(source);
        var clone = JsonSerializer.Deserialize<T>(json) ?? throw new InvalidOperationException("Η αντιγραφή απέτυχε.");
        if (clone is ExamQuestion question) question.NormalizeLegacyStructures();
        if (clone is ExamSection section)
            foreach (var item in section.Questions) item.NormalizeLegacyStructures();
        return clone;
    }

    private void SelectQuestion(ExamQuestion? question)
    {
        if (question is null) return;
        SelectedQuestion = question;
        WorkspaceTabIndex = 1;
    }

    private static string GetSectionPrefix(ExamSection section)
    {
        // «ΘΕΜΑ Α (αντίγραφο)» → «Α»: αγνοείται ό,τι βρίσκεται σε παρενθέσεις.
        var title = System.Text.RegularExpressions.Regex.Replace(section.Title ?? string.Empty, @"\([^)]*\)", " ");
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? "Ε" : words[^1];
    }

    private void WireExam(ExamDocument exam)
    {
        exam.PropertyChanged += Exam_PropertyChanged;
        exam.Sections.CollectionChanged += Sections_CollectionChanged;
        foreach (var section in exam.Sections) WireSection(section);
    }

    private void UnwireExam(ExamDocument exam)
    {
        exam.PropertyChanged -= Exam_PropertyChanged;
        exam.Sections.CollectionChanged -= Sections_CollectionChanged;
        foreach (var section in exam.Sections) UnwireSection(section);
    }

    private void WireSection(ExamSection section)
    {
        section.PropertyChanged += Section_PropertyChanged;
        section.Questions.CollectionChanged += Questions_CollectionChanged;
        foreach (var question in section.Questions) question.PropertyChanged += Question_PropertyChanged;
    }

    private void UnwireSection(ExamSection section)
    {
        section.PropertyChanged -= Section_PropertyChanged;
        section.Questions.CollectionChanged -= Questions_CollectionChanged;
        foreach (var question in section.Questions) question.PropertyChanged -= Question_PropertyChanged;
    }

    private void Sections_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        MarkDirty();
        if (e.OldItems is not null)
            foreach (ExamSection section in e.OldItems) UnwireSection(section);
        if (e.NewItems is not null)
            foreach (ExamSection section in e.NewItems) WireSection(section);
        RefreshTotals();
        InvalidatePreview();
    }

    private void Questions_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        MarkDirty();
        if (e.OldItems is not null)
            foreach (ExamQuestion question in e.OldItems) question.PropertyChanged -= Question_PropertyChanged;
        if (e.NewItems is not null)
            foreach (ExamQuestion question in e.NewItems) question.PropertyChanged += Question_PropertyChanged;
        RefreshTotals();
        InvalidatePreview();
    }

    private void Exam_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ExamDocument.TotalPoints)) MarkDirty();
        if (e.PropertyName == nameof(ExamDocument.GroupCount))
        {
            RefreshGroupNames();
            if (PreviewGroupIndex >= Exam.GroupCount) PreviewGroupIndex = 0;
        }
        if (e.PropertyName == nameof(ExamDocument.Kind)) EnsureProjectDefaults();
        RaiseDerivedExamProperties();
        InvalidatePreview();
    }

    private void RaiseDerivedExamProperties()
    {
        Raise(nameof(TotalStatus));
        Raise(nameof(TotalPointsText));
        Raise(nameof(PointsOk));
        Raise(nameof(ExamSubtitle));
        Raise(nameof(HasGroups));
        Raise(nameof(GroupsSummary));
        Raise(nameof(IsProject));
        Raise(nameof(IsNotProject));
        Raise(nameof(HasGradebookLink));
        Raise(nameof(GradebookSummary));
        Raise(nameof(GradebookAssessmentText));
        Raise(nameof(CanPushToGradebook));
        Raise(nameof(ExportScopeLabel));
        Raise(nameof(WindowTitle));
    }

    private void Section_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        MarkDirty();
        InvalidatePreview();
    }

    private void Question_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        MarkDirty();
        if (e.PropertyName == nameof(ExamQuestion.Points)) RefreshTotals();
        if (sender is ExamQuestion question && e.PropertyName == nameof(ExamQuestion.Type))
            EnsureQuestionStructure(question);
        InvalidatePreview();
    }

    private static void EnsureQuestionStructure(ExamQuestion question)
    {
        if (question.Type == QuestionType.TrueFalse && question.TrueFalseItems.Count == 0)
        {
            question.TrueFalseItems.Add(new TrueFalseItem { Statement = "Νέα πρόταση", IsTrue = true });
        }
        else if (question.Type == QuestionType.Matching && question.MatchingLeftItems.Count == 0 && question.MatchingRightItems.Count == 0)
        {
            var left1 = new MatchingLeftItem { Text = "Στοιχείο Α1" };
            var left2 = new MatchingLeftItem { Text = "Στοιχείο Α2" };
            var right1 = new MatchingRightItem { Text = "Στοιχείο Β1" };
            var right2 = new MatchingRightItem { Text = "Στοιχείο Β2" };
            question.MatchingLeftItems.Add(left1);
            question.MatchingLeftItems.Add(left2);
            question.MatchingRightItems.Add(right1);
            question.MatchingRightItems.Add(right2);
            question.MatchingRelations.Add(new MatchingRelation { LeftItemId = left1.Id, RightItemId = right1.Id });
            question.MatchingRelations.Add(new MatchingRelation { LeftItemId = left2.Id, RightItemId = right2.Id });
            question.MatchingShuffleSeed = Random.Shared.Next(1, int.MaxValue);
        }
        else if (question.Type == QuestionType.FillBlank && question.FillBlankSentences.Count == 0)
        {
            question.Text = string.IsNullOrWhiteSpace(question.Text) || question.Text == "Νέα ερώτηση"
                ? "Να συμπληρώσετε τα κενά στις παρακάτω προτάσεις."
                : question.Text;
            question.FillBlankSentences.Add(new FillBlankSentence { MarkedText = "Νέα πρόταση" });
        }
        else if (question.Type == QuestionType.MultipleChoice && question.MultipleChoiceOptions.Count == 0)
        {
            question.MultipleChoiceOptions.Add(new MultipleChoiceOption { Text = "Επιλογή 1", IsCorrect = true });
            question.MultipleChoiceOptions.Add(new MultipleChoiceOption { Text = "Επιλογή 2" });
            question.MultipleChoiceOptions.Add(new MultipleChoiceOption { Text = "Επιλογή 3" });
            question.MultipleChoiceOptions.Add(new MultipleChoiceOption { Text = "Επιλογή 4" });
        }
    }

    private static void NormalizeExam(ExamDocument exam)
    {
        foreach (var section in exam.Sections)
            foreach (var question in section.Questions)
                question.NormalizeLegacyStructures();
    }

    private static string CreateExamSnapshot(ExamDocument exam) =>
        JsonSerializer.Serialize(exam);

    private void CaptureCleanState()
    {
        _cleanExamSnapshot = CreateExamSnapshot(Exam);
        IsDirty = false;
    }

    private void MarkDirty() => IsDirty = true;

    /// <summary>
    /// Πριν αντικατασταθεί το τρέχον διαγώνισμα: Ναι = αποθήκευση, Όχι = απόρριψη, Άκυρο = παραμονή.
    /// </summary>
    private async Task<bool> ConfirmDiscardChangesAsync()
    {
        if (!HasUnsavedChanges) return true;

        var result = MessageBox.Show(
            "Υπάρχουν μη αποθηκευμένες αλλαγές στο τρέχον διαγώνισμα.\n\nΝα αποθηκευτούν πριν συνεχίσεις;",
            "Μη αποθηκευμένες αλλαγές",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);

        if (result == MessageBoxResult.Cancel) return false;
        if (result == MessageBoxResult.Yes) return await SaveAsync();

        _storage.ClearRecovery();
        return true;
    }

    private void RefreshTotals()
    {
        foreach (var section in Exam.Sections) section.RefreshTotal();
        Exam.RefreshTotal();
        RaiseDerivedExamProperties();
        InvalidatePreview();
    }

    private void InvalidatePreview() => PreviewInvalidated?.Invoke(this, EventArgs.Empty);

    private static ExamDocument CreateSampleExam()
    {
        var exam = new ExamDocument();
        exam.Sections.Add(new ExamSection
        {
            Title = "ΘΕΜΑ Α",
            Questions = new ObservableCollection<ExamQuestion>
            {
                new()
                {
                    Code = "Α1",
                    Text = "Να χαρακτηρίσετε τις παρακάτω προτάσεις ως Σωστές ή Λανθασμένες.",
                    Points = 10,
                    Type = QuestionType.TrueFalse,
                    TrueFalseItems = new ObservableCollection<TrueFalseItem>
                    {
                        new() { Statement = "Η δομή επιλογής μπορεί να έχει δύο κλάδους.", IsTrue = true },
                        new() { Statement = "Η εντολή ΓΙΑ χρησιμοποιείται μόνο όταν δεν γνωρίζουμε το πλήθος επαναλήψεων.", IsTrue = false }
                    }
                },
                new() { Code = "Α2", Text = "Να γράψετε τον ορισμό της δομής δεδομένων.", Points = 15, AnswerLines = 8 }
            }
        });
        exam.Sections.Add(new ExamSection
        {
            Title = "ΘΕΜΑ Β",
            Questions = new ObservableCollection<ExamQuestion>
            {
                new() { Code = "Β1", Text = "Να μετατρέψετε τον παρακάτω αλγόριθμο σε πρόγραμμα ΓΛΩΣΣΑ.", Points = 25, AnswerLines = 16 }
            }
        });
        exam.Sections.Add(new ExamSection
        {
            Title = "ΘΕΜΑ Γ",
            Questions = new ObservableCollection<ExamQuestion>
            {
                new() { Code = "Γ1", Text = "Να γράψετε συνάρτηση που δέχεται πίνακα 10 ακεραίων και επιστρέφει το πλήθος των θετικών στοιχείων.", Points = 25, AnswerLines = 14 }
            }
        });
        exam.Sections.Add(new ExamSection
        {
            Title = "ΘΕΜΑ Δ",
            Questions = new ObservableCollection<ExamQuestion>
            {
                new() { Code = "Δ1", Text = "Να αναπτύξετε ολοκληρωμένο αλγόριθμο σύμφωνα με τις εκφωνήσεις του θέματος.", Points = 25, AnswerLines = 20 }
            }
        });
        return exam;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
