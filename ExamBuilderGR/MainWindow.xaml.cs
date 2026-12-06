using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using ExamBuilderGR.Models;
using ExamBuilderGR.Services;
using ExamBuilderGR.ViewModels;
using ExamBuilderGR.Views;

namespace ExamBuilderGR;

public partial class MainWindow : Window
{
    private readonly ExamDocumentRenderer _documentRenderer = new();
    private readonly ExamValidationService _validationService = new();
    private readonly DispatcherTimer _previewTimer;
    private readonly MainViewModel _viewModel;
    private bool _forceClose;

    public MainWindow()
    {
        InitializeComponent();

        _previewTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        _previewTimer.Tick += PreviewTimer_Tick;

        _viewModel = new MainViewModel();
        DataContext = _viewModel;
        _viewModel.PreviewInvalidated += ViewModel_PreviewInvalidated;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        RebuildPreview();
        await _viewModel.CheckRecoveryAsync();

        // Ο φύλακας υπενθυμίσεων ξεκινά αν υπάρχουν προγραμματισμένα διαγωνίσματα.
        var schedule = ScheduleService.Load();
        if (schedule.Entries.Count > 0) ReminderAgent.Apply(schedule.Settings);
        if (App.TeachdockKey is { } key)
        {
            _viewModel.UseTeachdockKey(key);
            Array.Clear(key);
        }
        if (App.OpenCalendarOnStart) _viewModel.OpenCalendarCommand.Execute(null);
        else if (App.OpenFileOnStart is { } file) await _viewModel.OpenFileAsync(file);
        else if (App.NewExamOnStart) _viewModel.NewExamCommand.Execute(null);
    }

    // ---------------------------------------------------------------- μενού

    private void ToolbarMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.ContextMenu is null) return;
        button.ContextMenu.DataContext = DataContext;
        OpenMenuBelow(button);
    }

    /// <summary>
    /// Μενού γραμμής δομής (θέμα/υποερώτημα): κρατά ως DataContext το ίδιο το στοιχείο,
    /// ώστε οι εντολές να ξέρουν σε ποιο θέμα ή υποερώτημα αναφέρονται.
    /// </summary>
    private void ItemMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.ContextMenu is null) return;
        button.ContextMenu.DataContext = button.DataContext;
        OpenMenuBelow(button);
    }

    private static void OpenMenuBelow(Button button)
    {
        button.ContextMenu!.PlacementTarget = button;
        button.ContextMenu.Placement = PlacementMode.Bottom;
        button.ContextMenu.HorizontalOffset = 0;
        button.ContextMenu.VerticalOffset = 4;
        button.ContextMenu.IsOpen = true;
    }

    private void OpenMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.ContextMenu is null) return;

        var menu = button.ContextMenu;
        menu.Items.Clear();
        menu.Items.Add(new MenuItem
        {
            Header = "Άνοιγμα αρχείου…",
            Tag = "",
            InputGestureText = "Ctrl+O",
            Command = _viewModel.OpenExamCommand
        });

        var recent = _viewModel.RecentFiles.ToList();
        if (recent.Count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Πρόσφατα", Tag = "", IsEnabled = false });

            foreach (var path in recent)
            {
                var header = new StackPanel();
                header.Children.Add(new TextBlock
                {
                    Text = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(path)),
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 420
                });
                header.Children.Add(new TextBlock
                {
                    Text = Path.GetDirectoryName(path) ?? string.Empty,
                    FontSize = 10.5,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 420,
                    Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush")
                });

                menu.Items.Add(new MenuItem
                {
                    Header = header,
                    ToolTip = path,
                    Command = _viewModel.OpenRecentCommand,
                    CommandParameter = path
                });
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem
            {
                Header = "Καθαρισμός λίστας",
                Tag = "",
                Command = _viewModel.ClearRecentCommand
            });
        }

        OpenMenuBelow(button);
    }

    private void ThemeMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.ContextMenu is null) return;

        var menu = button.ContextMenu;
        menu.Items.Clear();
        foreach (var theme in _viewModel.Themes)
        {
            var item = new MenuItem
            {
                Header = theme,
                IsCheckable = false,
                IsChecked = string.Equals(theme, _viewModel.SelectedTheme, StringComparison.OrdinalIgnoreCase),
                Tag = theme == "Classic Light" ? "" : ""
            };
            item.Click += (_, _) => _viewModel.SelectedTheme = theme;
            menu.Items.Add(item);
        }

        OpenMenuBelow(button);
    }

    // ---------------------------------------------------------------- κλείσιμο

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_forceClose) return;

        if (!_viewModel.HasUnsavedChanges)
        {
            _viewModel.DiscardRecovery();
            return;
        }

        // Cancel the current close request first. After the user's choice we issue a second,
        // intentional close with _forceClose=true. This avoids async Closing race conditions.
        e.Cancel = true;

        var result = MessageBox.Show(this,
            "Υπάρχουν μη αποθηκευμένες αλλαγές. Να αποθηκευτεί το διαγώνισμα πριν κλείσει η εφαρμογή;",
            "Μη αποθηκευμένες αλλαγές",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);

        if (result == MessageBoxResult.Cancel) return;

        if (result == MessageBoxResult.Yes && !await _viewModel.SaveAsync()) return;

        _viewModel.DiscardRecovery();
        _forceClose = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Close));
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _previewTimer.Stop();
        _viewModel.PreviewInvalidated -= ViewModel_PreviewInvalidated;
    }

    // ---------------------------------------------------------------- προεπισκόπηση

    private void ViewModel_PreviewInvalidated(object? sender, EventArgs e)
    {
        if (!_viewModel.Exam.GenerateAnswerKey && AnswerKeyPreviewToggle.IsChecked == true)
            AnswerKeyPreviewToggle.IsChecked = false;

        _previewTimer.Stop();
        _previewTimer.Start();
    }

    private void PreviewTimer_Tick(object? sender, EventArgs e)
    {
        _previewTimer.Stop();
        RebuildPreview();
    }

    private void RebuildPreview()
    {
        try
        {
            var group = _viewModel.PreviewGroupIndex;
            PreviewViewer.Document = AnswerKeyPreviewToggle.IsChecked == true && _viewModel.Exam.GenerateAnswerKey
                ? _documentRenderer.CreateAnswerKeyDocument(_viewModel.Exam, _viewModel.School, group)
                : _documentRenderer.CreateDocument(_viewModel.Exam, _viewModel.School, group);
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"Η προεπισκόπηση δεν ανανεώθηκε: {ex.Message}";
        }
    }

    private void AnswerKeyPreviewToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) RebuildPreview();
    }

    // ---------------------------------------------------------------- συμπλήρωση κενού

    private void UseSelectedBlank_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.DataContext is not FillBlankSentence sentence ||
            button.Tag is not TextBox editor) return;

        var selectedText = editor.SelectedText?.Trim();
        if (string.IsNullOrWhiteSpace(selectedText))
        {
            MessageBox.Show(this,
                "Επίλεξε πρώτα με το ποντίκι μία λέξη ή φράση μέσα στην πρόταση και πάτησε ξανά το κουμπί.",
                "Συμπλήρωση κενού", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (selectedText.Contains("[[", StringComparison.Ordinal) ||
            selectedText.Contains("]]", StringComparison.Ordinal))
        {
            MessageBox.Show(this,
                "Η επιλογή περιλαμβάνει ήδη δείκτη κενού. Επίλεξε μόνο καθαρό κείμενο που δεν έχει γίνει κενό.",
                "Συμπλήρωση κενού", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var start = editor.SelectionStart;
        var length = editor.SelectionLength;
        var current = editor.Text ?? string.Empty;
        var replacement = $"[[{current.Substring(start, length)}]]";
        sentence.MarkedText = current[..start] + replacement + current[(start + length)..];

        editor.Focus();
        editor.CaretIndex = Math.Min(sentence.MarkedText.Length, start + replacement.Length);
        _viewModel.StatusMessage = $"Δημιουργήθηκε νέο κενό με απάντηση «{selectedText}».";
        RebuildPreview();
    }

    private void RestoreFillBlankMarkers_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.DataContext is not FillBlankSentence sentence) return;

        sentence.MarkedText = sentence.OriginalText;
        _viewModel.StatusMessage = "Επαναφέρθηκαν όλες οι λέξεις της πρότασης.";
        RebuildPreview();
    }

    // ---------------------------------------------------------------- προέλεγχος, εκτύπωση, PDF

    private bool RunPreflight(bool forAnswerKey = false)
    {
        var issues = _validationService.Validate(_viewModel.Exam, _viewModel.School, forAnswerKey);
        var dialog = new PreflightWindow(issues)
        {
            Owner = this
        };
        return dialog.ShowDialog() == true;
    }

    private void Preflight_Click(object sender, RoutedEventArgs e)
    {
        var issues = _validationService.Validate(_viewModel.Exam, _viewModel.School,
            AnswerKeyPreviewToggle.IsChecked == true);
        var dialog = new PreflightWindow(issues)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private IReadOnlyList<int> CurrentGroup => [_viewModel.PreviewGroupIndex];

    private IReadOnlyList<int> AllGroups => Enumerable.Range(0, Math.Max(1, _viewModel.Exam.GroupCount)).ToList();

    private string GroupSuffix(IReadOnlyList<int> groups) =>
        !_viewModel.HasGroups
            ? string.Empty
            : groups.Count > 1
                ? " (όλες οι ομάδες)"
                : $" (Ομάδα {ExamVariantService.GetGroupLabel(groups[0])})";

    private void RunOutput(bool answerKey, bool exportPdf, IReadOnlyList<int> groups)
    {
        if (!RunPreflight(forAnswerKey: answerKey)) return;

        var what = answerKey ? "Το κλειδί λύσεων" : "Το διαγώνισμα";
        try
        {
            if (_documentRenderer.Print(_viewModel.Exam, _viewModel.School, answerKey, groups, this, exportPdf))
            {
                _viewModel.StatusMessage = exportPdf
                    ? $"{what}{GroupSuffix(groups)} στάλθηκε στον Microsoft Print to PDF."
                    : $"{what}{GroupSuffix(groups)} στάλθηκε για εκτύπωση.";
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, exportPdf ? "Σφάλμα εξαγωγής PDF" : "Σφάλμα εκτύπωσης",
                MessageBoxButton.OK, MessageBoxImage.Error);
            _viewModel.StatusMessage = exportPdf ? "Η εξαγωγή PDF απέτυχε." : "Η εκτύπωση απέτυχε.";
        }
    }

    private void Print_Click(object sender, RoutedEventArgs e) =>
        RunOutput(answerKey: false, exportPdf: false, CurrentGroup);

    private void ExportPdf_Click(object sender, RoutedEventArgs e) =>
        RunOutput(answerKey: false, exportPdf: true, CurrentGroup);

    private void PrintAnswerKey_Click(object sender, RoutedEventArgs e) =>
        RunOutput(answerKey: true, exportPdf: false, CurrentGroup);

    private void ExportAnswerKeyPdf_Click(object sender, RoutedEventArgs e) =>
        RunOutput(answerKey: true, exportPdf: true, CurrentGroup);

    private void PrintAllGroups_Click(object sender, RoutedEventArgs e) =>
        RunOutput(answerKey: false, exportPdf: false, AllGroups);

    private void ExportAllGroupsPdf_Click(object sender, RoutedEventArgs e) =>
        RunOutput(answerKey: false, exportPdf: true, AllGroups);

    private void ExportAllGroupsAnswerKeyPdf_Click(object sender, RoutedEventArgs e) =>
        RunOutput(answerKey: true, exportPdf: true, AllGroups);

    // ---------------------------------------------------------------- θέματα

    private void OpenSectionSettings_Click(object sender, RoutedEventArgs e)
    {
        ExamSection? section = null;

        if (sender is FrameworkElement element)
        {
            section = element.Tag as ExamSection ?? element.DataContext as ExamSection;
        }

        section ??= _viewModel.SelectedSection;
        if (section is null) return;

        _viewModel.SelectedSection = section;

        var dialog = new SectionSettingsWindow(section)
        {
            Owner = this
        };

        dialog.ShowDialog();
        RebuildPreview();
    }
}
