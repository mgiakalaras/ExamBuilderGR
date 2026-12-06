using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ExamBuilderGR.Models;
using ExamBuilderGR.Services;

namespace ExamBuilderGR.Views;

/// <summary>
/// Ημερολόγιο διαγωνισμάτων: προγραμματισμός ανά τμήμα/μάθημα, ύλη, προθεσμία ειδοποίησης μαθητών,
/// μεταθέσεις, υπενθυμίσεις Windows και συγχρονισμός με το Outlook.
/// </summary>
public partial class CalendarWindow : Window
{
    private static readonly CultureInfo Greek = ScheduleService.Greek;
    private static readonly string[] Kinds = ["Διαγώνισμα", "Ολιγόλεπτο τεστ", "Εργασία", "Τελική εξέταση"];

    private readonly ScheduleData _data;
    private readonly ExamDocument? _currentExam;
    private readonly string? _currentExamPath;
    private readonly string? _gradebookDbPath;
    private List<GbTeaching> _teachings = new();
    private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private ScheduledExam? _original;
    private ScheduledExam? _edit;
    private bool _isNew;
    private bool _internalChange;

    /// <summary>Αρχείο διαγωνίσματος που ζήτησε να ανοίξει ο χρήστης από το ημερολόγιο.</summary>
    public string? ExamToOpen { get; private set; }

    public CalendarWindow(ExamDocument? currentExam, string? currentExamPath, string? gradebookDbPath)
    {
        InitializeComponent();
        _data = ScheduleService.Load();
        _currentExam = currentExam;
        _currentExamPath = currentExamPath;
        _gradebookDbPath = gradebookDbPath;
        Loaded += (_, _) => LoadGradebook();
        KindCombo.ItemsSource = Kinds;
        FromExamButton.IsEnabled = currentExam is not null;

        foreach (var name in new[] { "Δευ", "Τρί", "Τετ", "Πέμ", "Παρ", "Σάβ", "Κυρ" })
            DayNames.Children.Add(new TextBlock
            {
                Text = name, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = (Brush)FindResource("TextSecondaryBrush")
            });

        LoadSettingsControls();
        Refresh();

        // Αν το τρέχον διαγώνισμα είναι ήδη προγραμματισμένο, το δείχνουμε αμέσως.
        if (currentExam is not null && _data.Entries.FirstOrDefault(e => e.ExamId == currentExam.Id) is { } linked)
            Select(linked);
    }

    // ------------------------------------------------------------------ λίστα και μήνας

    public sealed record UpcomingRow(ScheduledExam Entry, string DateText, string DaysText, string Title, string NotifyText, Brush NotifyBrush);
    public sealed record ReminderRow(string When, string Label, Brush Brush);

    private void Refresh()
    {
        var today = DateTime.Today;
        var upcoming = _data.Entries.Where(e => e.Date >= today).OrderBy(e => e.Date).ThenBy(e => e.StartTime).ToList();

        var rows = upcoming.Select(e =>
        {
            var days = (e.Date - today).Days;
            var daysText = days switch { 0 => "σήμερα", 1 => "αύριο", _ => $"σε {days} μέρες" };
            string notify;
            Brush brush;
            if (e.StudentsNotified)
            {
                notify = "✓ Ειδοποιήθηκαν οι μαθητές";
                brush = (Brush)FindResource("SuccessBrush");
            }
            else
            {
                var left = (e.NotifyBy - today).Days;
                notify = left < 0
                    ? $"Η ειδοποίηση έπρεπε να γίνει ως {e.NotifyBy.ToString("d/M", Greek)}!"
                    : $"Ειδοποίηση μαθητών ως {e.NotifyBy.ToString("ddd d/M", Greek)}" + (left == 0 ? " (σήμερα)" : string.Empty);
                brush = (Brush)FindResource(left <= 5 ? (left < 0 ? "DangerBrush" : "WarningBrush") : "TextSecondaryBrush");
            }
            return new UpcomingRow(e, e.Date.ToString("ddd d MMM", Greek) + (e.StartTime is { } t ? $" · {t:hh\\:mm}" : string.Empty),
                daysText, $"{e.Kind} · {e.Display}", notify, brush);
        }).ToList();

        UpcomingList.SelectionChanged -= UpcomingList_SelectionChanged;
        UpcomingList.ItemsSource = rows;
        UpcomingList.SelectedItem = rows.FirstOrDefault(r => r.Entry.Id == _original?.Id);
        UpcomingList.SelectionChanged += UpcomingList_SelectionChanged;
        UpcomingEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var pending = upcoming.Count(e => !e.StudentsNotified && e.NotifyBy <= today.AddDays(_data.Settings.PrepDaysBeforeNotify));
        SummaryText.Text = upcoming.Count == 0
            ? "Προγραμμάτισε διαγωνίσματα και ύλη· οι υπενθυμίσεις έρχονται μόνες τους."
            : $"{upcoming.Count} επόμενα διαγωνίσματα" + (pending > 0 ? $" · {pending} θέλουν ειδοποίηση μαθητών σύντομα" : string.Empty);

        RefreshPickLists();
        BuildMonth();
    }

    /// <summary>Τμήματα και μαθήματα από το GradeBook GR (τρέχουσα χρονιά), ώστε να επιλέγονται αντί να γράφονται.</summary>
    private void LoadGradebook()
    {
        if (string.IsNullOrWhiteSpace(_gradebookDbPath) || !File.Exists(_gradebookDbPath)) return;
        try
        {
            if (!GradebookPasswordWindow.EnsureUnlocked(_gradebookDbPath, this))
            {
                SetStatus("Χωρίς τον κωδικό του GradeBook τα τμήματα και τα μαθήματα γράφονται με το χέρι.");
                return;
            }
            var all = GradebookService.LoadCatalog(_gradebookDbPath).Teachings;
            _teachings = all.Any(t => t.YearIsActive) ? all.Where(t => t.YearIsActive).ToList() : all.ToList();
            RefreshPickLists();
        }
        catch (Exception ex)
        {
            SetStatus($"GradeBook: {ex.Message}");
        }
    }

    private void RefreshPickLists()
    {
        var sections = _teachings.Select(t => t.SectionName)
            .Concat(_data.Entries.Select(e => e.Section))
            .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(s => s).ToList();
        var text = SectionCombo.Text;
        SectionCombo.ItemsSource = sections;
        if (SectionCombo.Text != text) SectionCombo.Text = text;
        UpdateCourses();
    }

    /// <summary>Τα μαθήματα του τμήματος που επιλέχθηκε (όλα, αν το τμήμα δεν είναι στο GradeBook).</summary>
    private void UpdateCourses()
    {
        var section = _edit?.Section.Trim() ?? string.Empty;
        var ofSection = _teachings.Where(t => string.Equals(t.SectionName, section, StringComparison.CurrentCultureIgnoreCase))
            .Select(t => t.CourseName).Distinct().OrderBy(c => c).ToList();
        var courses = ofSection.Count > 0
            ? ofSection
            : _teachings.Select(t => t.CourseName).Concat(_data.Entries.Select(e => e.Course))
                .Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(c => c).ToList();

        var text = CourseCombo.Text;
        CourseCombo.ItemsSource = courses;
        if (CourseCombo.Text != text) CourseCombo.Text = text;

        // Τμήμα με ένα μόνο μάθημα: συμπληρώνεται μόνο του.
        if (_edit is not null && string.IsNullOrWhiteSpace(_edit.Course) && ofSection.Count == 1)
            _edit.Course = ofSection[0];
    }

    private void BuildMonth()
    {
        MonthTitle.Text = Greek.TextInfo.ToTitleCase(_month.ToString("MMMM yyyy", Greek));
        MonthGrid.Children.Clear();

        var offset = ((int)_month.DayOfWeek + 6) % 7; // η εβδομάδα ξεκινά Δευτέρα
        var first = _month.AddDays(-offset);
        var accent = (Brush)FindResource("AccentBrush");
        var warning = (Brush)FindResource("WarningBrush");
        var accent2 = (Brush)FindResource("Accent2Brush");

        for (var i = 0; i < 42; i++)
        {
            var day = first.AddDays(i);
            var inMonth = day.Month == _month.Month;
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = day.Day.ToString(CultureInfo.InvariantCulture),
                FontSize = 12, FontWeight = day == DateTime.Today ? FontWeights.Bold : FontWeights.Normal,
                Foreground = day == DateTime.Today ? accent : (Brush)FindResource(inMonth ? "TextPrimaryBrush" : "TextSecondaryBrush"),
                Margin = new Thickness(2, 0, 0, 3)
            });

            var chips = new List<(ScheduledExam Entry, string Text, Brush Brush, int Order)>();
            foreach (var entry in _data.Entries)
            {
                if (entry.Date == day) chips.Add((entry, $"{entry.ShortDisplay} · {Short(entry.Kind)}", accent, 0));
                if (!entry.StudentsNotified)
                {
                    if (entry.NotifyBy == day) chips.Add((entry, $"Ειδοπ. {entry.ShortDisplay}", warning, 1));
                    if (entry.NotifyBy.AddDays(-_data.Settings.PrepDaysBeforeNotify) == day)
                        chips.Add((entry, $"Ύλη {entry.ShortDisplay}", accent2, 2));
                }
                if (!entry.CopiesReady && entry.Date.AddDays(-_data.Settings.PrintDaysBefore) == day)
                    chips.Add((entry, $"Φωτοτ. {entry.ShortDisplay}", accent2, 2));
            }

            foreach (var chip in chips.OrderBy(c => c.Order).Take(3))
            {
                var border = new Border
                {
                    Background = chip.Brush, CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(0, 0, 0, 2), Cursor = Cursors.Hand, Opacity = chip.Order == 0 ? 1 : 0.85,
                    ToolTip = $"{chip.Entry.Kind} · {chip.Entry.Display} · {chip.Entry.Date.ToString("d/M/yyyy", Greek)}",
                    Child = new TextBlock
                    {
                        Text = chip.Text, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = Brushes.White, FontWeight = chip.Order == 0 ? FontWeights.SemiBold : FontWeights.Normal
                    }
                };
                var target = chip.Entry;
                border.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    Select(target);
                };
                panel.Children.Add(border);
            }
            if (chips.Count > 3)
                panel.Children.Add(new TextBlock { Text = $"+{chips.Count - 3}", FontSize = 10, Foreground = (Brush)FindResource("TextSecondaryBrush") });

            var cell = new Border
            {
                Child = panel, Padding = new Thickness(4), Margin = new Thickness(2), CornerRadius = new CornerRadius(6),
                Background = (Brush)FindResource(inMonth ? "PanelAltBackgroundBrush" : "PanelBackgroundBrush"),
                BorderBrush = day == DateTime.Today ? accent : (Brush)FindResource("BorderBrush"),
                BorderThickness = new Thickness(day == DateTime.Today ? 1.5 : 1),
                ToolTip = "Διπλό κλικ: νέο διαγώνισμα αυτή τη μέρα", ClipToBounds = true
            };
            cell.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2) NewEntry(day);
            };
            MonthGrid.Children.Add(cell);
        }
    }

    private static string Short(string kind) => kind switch
    {
        "Ολιγόλεπτο τεστ" => "Τεστ",
        "Τελική εξέταση" => "Τελική",
        "Διαγώνισμα" => "Διαγ.",
        _ => kind
    };

    private void PrevMonth_Click(object sender, RoutedEventArgs e) { _month = _month.AddMonths(-1); BuildMonth(); }
    private void NextMonth_Click(object sender, RoutedEventArgs e) { _month = _month.AddMonths(1); BuildMonth(); }
    private void Today_Click(object sender, RoutedEventArgs e) { _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); BuildMonth(); }

    private void UpcomingList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (UpcomingList.SelectedItem is UpcomingRow row) Select(row.Entry);
    }

    // ------------------------------------------------------------------ επεξεργασία

    private void Select(ScheduledExam entry, bool isNew = false)
    {
        if (_edit is not null) _edit.PropertyChanged -= Edit_PropertyChanged;
        _original = entry;
        _isNew = isNew;
        _edit = entry.Clone();
        _edit.PropertyChanged += Edit_PropertyChanged;

        EditorPanel.DataContext = _edit;
        EditorPanel.Visibility = Visibility.Visible;
        EditorEmpty.Visibility = Visibility.Collapsed;
        MoveReasonBox.Text = string.Empty;
        OpenExamButton.IsEnabled = !string.IsNullOrWhiteSpace(entry.ExamFilePath) && File.Exists(AppPaths.FromStoredPath(entry.ExamFilePath));
        HistoryList.ItemsSource = entry.History;
        HistoryPanel.Visibility = entry.History.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateCourses();

        if (entry.Date.Year != _month.Year || entry.Date.Month != _month.Month)
        {
            _month = new DateTime(entry.Date.Year, entry.Date.Month, 1);
            BuildMonth();
        }
        UpcomingList.SelectionChanged -= UpcomingList_SelectionChanged;
        UpcomingList.SelectedItem = (UpcomingList.ItemsSource as IEnumerable<UpcomingRow>)?.FirstOrDefault(r => r.Entry.Id == entry.Id);
        UpcomingList.SelectionChanged += UpcomingList_SelectionChanged;
        UpdateEditorInfo();
    }

    private void Edit_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_edit is null) return;
        switch (e.PropertyName)
        {
            case nameof(ScheduledExam.Section):
                UpdateCourses();
                break;
            case nameof(ScheduledExam.Date) when !_edit.NotifyByManual:
                _internalChange = true;
                _edit.NotifyBy = ScheduleService.DefaultNotifyBy(_edit.Date, _data.Settings);
                _internalChange = false;
                break;
            case nameof(ScheduledExam.NotifyBy) when !_internalChange:
                _edit.NotifyByManual = true;
                break;
        }
        UpdateEditorInfo();
    }

    private void UpdateEditorInfo()
    {
        if (_edit is null || _original is null) return;

        var moved = !_isNew && _edit.Date != _original.Date;
        MovePanel.Visibility = moved ? Visibility.Visible : Visibility.Collapsed;
        if (moved)
            MoveText.Text = $"Μετάθεση: {_original.Date.ToString("ddd d/M/yyyy", Greek)} → {_edit.Date.ToString("ddd d/M/yyyy", Greek)}" +
                            (_original.StudentsNotified ? "\nΟι μαθητές είχαν ειδοποιηθεί: ενημέρωσέ τους για τη νέα ημερομηνία." : string.Empty);

        NotifyHint.Text = _edit.NotifyByManual
            ? "Ορισμένη από εσένα."
            : $"Αυτόματα: {Describe(_data.Settings)} πριν από το διαγώνισμα.";

        var now = DateTime.Now;
        RemindersList.ItemsSource = ScheduleService.GetReminders(_edit, _data.Settings).Select(r => new ReminderRow(
            r.Due.ToString("ddd d/M · HH:mm", Greek),
            ScheduleService.KindLabel(r.Kind) + (r.Expires <= now ? " (πέρασε)" : string.Empty),
            (Brush)FindResource(r.Expires <= now ? "TextSecondaryBrush" : r.Kind switch
            {
                ReminderKind.Notify => "WarningBrush",
                ReminderKind.ExamDay => "AccentBrush",
                _ => "Accent2Brush"
            }))).ToList();
    }

    private static string Describe(ScheduleSettings settings)
    {
        var parts = new List<string>();
        if (settings.NotifyMonthsBefore > 0) parts.Add(settings.NotifyMonthsBefore == 1 ? "1 μήνας" : $"{settings.NotifyMonthsBefore} μήνες");
        if (settings.NotifyDaysBefore > 0) parts.Add(settings.NotifyDaysBefore == 1 ? "1 μέρα" : $"{settings.NotifyDaysBefore} μέρες");
        return parts.Count == 0 ? "την ίδια μέρα" : string.Join(" και ", parts);
    }

    private void NewEntry(DateTime date)
    {
        var entry = new ScheduledExam { Date = date, NotifyBy = ScheduleService.DefaultNotifyBy(date, _data.Settings) };
        Select(entry, isNew: true);
        SetStatus("Νέο διαγώνισμα: συμπλήρωσε τμήμα, μάθημα και ύλη και πάτα «Αποθήκευση».");
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        var showingThisMonth = _month.Year == DateTime.Today.Year && _month.Month == DateTime.Today.Month;
        NewEntry(showingThisMonth ? DateTime.Today.AddDays(30) : _month.AddDays(14));
    }

    private void FromExam_Click(object sender, RoutedEventArgs e)
    {
        if (_currentExam is not { } exam) return;
        if (_data.Entries.FirstOrDefault(x => x.ExamId == exam.Id) is { } existing)
        {
            Select(existing);
            SetStatus("Αυτό το διαγώνισμα είναι ήδη στο ημερολόγιο.");
            return;
        }

        var date = exam.IsProject && exam.ProjectDueDate is DateTime due ? due : exam.ExamDate;
        var section = exam.Gradebook?.SectionName;
        if (string.IsNullOrWhiteSpace(section)) section = $"{exam.Grade} {exam.ClassSection}".Trim();
        var entry = new ScheduledExam
        {
            Section = section,
            Course = string.IsNullOrWhiteSpace(exam.Gradebook?.CourseName) ? exam.Subject : exam.Gradebook!.CourseName,
            Kind = exam.Kind switch
            {
                AssessmentKind.Test => "Ολιγόλεπτο τεστ",
                AssessmentKind.Project => "Εργασία",
                AssessmentKind.FinalExam => "Τελική εξέταση",
                _ => "Διαγώνισμα"
            },
            Date = date,
            NotifyBy = ScheduleService.DefaultNotifyBy(date, _data.Settings),
            ExamId = exam.Id,
            ExamFilePath = _currentExamPath is null ? null : AppPaths.ToStoredPath(_currentExamPath)
        };
        Select(entry, isNew: true);
        SetStatus("Συμπλήρωσε την ύλη και πάτα «Αποθήκευση».");
    }

    private void ResetNotifyBy_Click(object sender, RoutedEventArgs e)
    {
        if (_edit is null) return;
        _internalChange = true;
        _edit.NotifyByManual = false;
        _edit.NotifyBy = ScheduleService.DefaultNotifyBy(_edit.Date, _data.Settings);
        _internalChange = false;
        UpdateEditorInfo();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_edit is null || _original is null) return;
        if (string.IsNullOrWhiteSpace(_edit.Section) && string.IsNullOrWhiteSpace(_edit.Course))
        {
            SetStatus("Γράψε τουλάχιστον τμήμα ή μάθημα.");
            return;
        }
        if (!string.IsNullOrWhiteSpace(_edit.Time) && _edit.StartTime is null)
        {
            SetStatus("Η ώρα γράφεται ως ΩΩ:ΛΛ, π.χ. 08:15 (ή άφησέ την κενή).");
            return;
        }

        var moved = !_isNew && _edit.Date != _original.Date;
        if (moved)
        {
            var reason = MoveReasonBox.Text.Trim();
            _edit.History.Add($"{_original.Date.ToString("d/M/yyyy", Greek)} → {_edit.Date.ToString("d/M/yyyy", Greek)}" +
                              (reason.Length > 0 ? $" · {reason}" : string.Empty) +
                              $" (αλλαγή {DateTime.Now.ToString("d/M", Greek)})");
        }
        _edit.Section = _edit.Section.Trim();
        _edit.Course = _edit.Course.Trim();
        _edit.Revision++;

        var index = _data.Entries.FindIndex(x => x.Id == _edit.Id);
        if (index >= 0) _data.Entries[index] = _edit; else _data.Entries.Add(_edit);

        var outlookNote = SyncOutlook(_edit);
        if (!Persist()) return;
        ReminderAgent.Apply(_data.Settings);

        var saved = _edit;
        Refresh();
        Select(saved);
        SetStatus((moved ? "Η μετάθεση καταχωρίστηκε· οι υπενθυμίσεις μετακινήθηκαν." : "Αποθηκεύτηκε.") + outlookNote +
                  (moved && saved.StudentsNotified ? " Μην ξεχάσεις να ενημερώσεις τους μαθητές για τη νέα ημερομηνία." : string.Empty));
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_original is null) return;
        if (_isNew)
        {
            ClearEditor();
            return;
        }
        if (MessageBox.Show($"Να διαγραφεί από το ημερολόγιο το «{_original.Kind} · {_original.Display}» της {_original.Date.ToString("d/M/yyyy", Greek)};",
                "Ημερολόγιο", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        var note = string.Empty;
        if (_original.OutlookIds.Count > 0 && OutlookCalendarService.IsClassicOutlookInstalled)
        {
            try { WithWaitCursor(() => OutlookCalendarService.Delete(_original)); note = " Σβήστηκε και από το Outlook."; }
            catch (Exception ex) { note = $" Το Outlook δεν ενημερώθηκε: {ex.Message}"; }
        }
        _data.Entries.RemoveAll(x => x.Id == _original.Id);
        if (!Persist()) return;
        ClearEditor();
        Refresh();
        SetStatus("Διαγράφηκε." + note);
    }

    private void ClearEditor()
    {
        if (_edit is not null) _edit.PropertyChanged -= Edit_PropertyChanged;
        _edit = null;
        _original = null;
        EditorPanel.DataContext = null;
        EditorPanel.Visibility = Visibility.Collapsed;
        EditorEmpty.Visibility = Visibility.Visible;
    }

    private void CopyAnnouncement_Click(object sender, RoutedEventArgs e)
    {
        if (_edit is null) return;
        try
        {
            Clipboard.SetText(ScheduleService.Announcement(_edit));
            SetStatus("Η ανακοίνωση (ημερομηνία + ύλη) αντιγράφηκε· επικόλλησέ τη όπου θέλεις.");
        }
        catch (Exception ex)
        {
            SetStatus($"Δεν έγινε αντιγραφή: {ex.Message}");
        }
    }

    private void OpenExam_Click(object sender, RoutedEventArgs e)
    {
        if (_original?.ExamFilePath is not { } stored) return;
        ExamToOpen = AppPaths.FromStoredPath(stored);
        DialogResult = true;
    }

    private void ExportIcs_Click(object sender, RoutedEventArgs e)
    {
        var upcoming = _data.Entries.Where(x => x.Date >= DateTime.Today).OrderBy(x => x.Date).ToList();
        if (upcoming.Count == 0)
        {
            SetStatus("Δεν υπάρχουν επόμενα διαγωνίσματα για εξαγωγή.");
            return;
        }
        try
        {
            var path = OutlookCalendarService.ExportIcs(upcoming, _data.Settings, "Διαγωνίσματα.ics");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            SetStatus($"Δημιουργήθηκε το {path}. Αν δεν άνοιξε μόνο του, άνοιξέ το με το Outlook ή στείλ' το στο κινητό.");
        }
        catch (Exception ex)
        {
            SetStatus($"Η εξαγωγή απέτυχε: {ex.Message}");
        }
    }

    private string SyncOutlook(ScheduledExam entry)
    {
        if (!_data.Settings.OutlookSync) return string.Empty;
        if (!OutlookCalendarService.IsClassicOutlookInstalled)
            return " (Δεν βρέθηκε το κλασικό Outlook: για το κινητό χρησιμοποίησε «Εξαγωγή .ics».)";
        try
        {
            WithWaitCursor(() => OutlookCalendarService.Sync(entry, _data.Settings));
            return " Ενημερώθηκε και το Outlook.";
        }
        catch (Exception ex)
        {
            return $" Το Outlook δεν ενημερώθηκε: {ex.Message}";
        }
    }

    private bool Persist()
    {
        try
        {
            ScheduleService.Save(_data);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Το ημερολόγιο δεν αποθηκεύτηκε:\n{ex.Message}", "Ημερολόγιο", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    // ------------------------------------------------------------------ ρυθμίσεις

    private void SettingsToggle_Changed(object sender, RoutedEventArgs e)
    {
        var show = SettingsToggle.IsChecked == true;
        SettingsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UpcomingPanel.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (show) LoadSettingsControls();
    }

    private void LoadSettingsControls()
    {
        var s = _data.Settings;
        NotifyMonthsBox.Text = s.NotifyMonthsBefore.ToString(CultureInfo.InvariantCulture);
        NotifyDaysBox.Text = s.NotifyDaysBefore.ToString(CultureInfo.InvariantCulture);
        PrepDaysBox.Text = s.PrepDaysBeforeNotify.ToString(CultureInfo.InvariantCulture);
        PrintDaysBox.Text = s.PrintDaysBefore.ToString(CultureInfo.InvariantCulture);
        ReminderTimeBox.Text = s.ReminderTime;
        WindowsNotificationsCheck.IsChecked = s.WindowsNotifications;
        OutlookSyncCheck.IsChecked = s.OutlookSync;

        WindowsNote.Text = AppPaths.IsOnRemovableDrive
            ? "Φορητή λειτουργία (φλασάκι): οι ειδοποιήσεις έρχονται μόνο όσο τρέχει το ExamBuilder."
            : "Έρχονται και όταν το ExamBuilder είναι κλειστό (ξεκινά αθόρυβα με τα Windows). Αν ο υπολογιστής ήταν κλειστός, εμφανίζονται μόλις ανοίξει.";
        OutlookNote.Text = OutlookCalendarService.IsClassicOutlookInstalled
            ? "✓ Βρέθηκε το Outlook: κάθε αποθήκευση/μετάθεση περνά τα ραντεβού με υπενθύμιση. Αν ο λογαριασμός συγχρονίζεται, τα βλέπεις και στο κινητό."
            : "Δεν βρέθηκε το κλασικό Outlook. Με «Εξαγωγή .ics» τα περνάς στο νέο Outlook ή στο κινητό.";
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        static bool Num(string text, int max, out int value) =>
            int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0 && value <= max;

        if (!Num(NotifyMonthsBox.Text, 6, out var months) || !Num(NotifyDaysBox.Text, 60, out var days) ||
            !Num(PrepDaysBox.Text, 30, out var prep) || !Num(PrintDaysBox.Text, 30, out var print))
        {
            SetStatus("Οι προθεσμίες είναι ακέραιοι αριθμοί (μήνες 0–6, μέρες 0–60).");
            return;
        }
        if (!TimeSpan.TryParse(ReminderTimeBox.Text.Trim(), CultureInfo.InvariantCulture, out var time) || time >= TimeSpan.FromDays(1))
        {
            SetStatus("Η ώρα γράφεται ως ΩΩ:ΛΛ, π.χ. 07:30.");
            return;
        }

        var s = _data.Settings;
        s.NotifyMonthsBefore = months;
        s.NotifyDaysBefore = days;
        s.PrepDaysBeforeNotify = prep;
        s.PrintDaysBefore = print;
        s.ReminderTime = time.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        s.WindowsNotifications = WindowsNotificationsCheck.IsChecked == true;
        s.OutlookSync = OutlookSyncCheck.IsChecked == true;

        // Οι προθεσμίες που δεν όρισε ο χρήστης με το χέρι ακολουθούν τις νέες ρυθμίσεις.
        var upcoming = _data.Entries.Where(x => x.Date >= DateTime.Today).ToList();
        foreach (var entry in upcoming.Where(x => !x.NotifyByManual))
            entry.NotifyBy = ScheduleService.DefaultNotifyBy(entry.Date, s);

        var note = string.Empty;
        if (s.OutlookSync && OutlookCalendarService.IsClassicOutlookInstalled && upcoming.Count > 0)
        {
            try
            {
                WithWaitCursor(() => { foreach (var entry in upcoming) OutlookCalendarService.Sync(entry, s); });
                note = " Το Outlook ενημερώθηκε.";
            }
            catch (Exception ex)
            {
                note = $" Το Outlook δεν ενημερώθηκε: {ex.Message}";
            }
        }

        if (!Persist()) return;
        ReminderAgent.Apply(s);
        LoadSettingsControls();
        Refresh();
        if (_original is not null && !_isNew && _data.Entries.FirstOrDefault(x => x.Id == _original.Id) is { } current) Select(current);
        SetStatus("Οι ρυθμίσεις αποθηκεύτηκαν." + note);
    }

    // ------------------------------------------------------------------ βοηθητικά

    private void SetStatus(string text) => StatusText.Text = text;

    private static void WithWaitCursor(Action action)
    {
        Mouse.OverrideCursor = Cursors.Wait;
        try { action(); }
        finally { Mouse.OverrideCursor = null; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
