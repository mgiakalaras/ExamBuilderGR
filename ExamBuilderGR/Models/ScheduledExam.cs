using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ExamBuilderGR.Models;

/// <summary>Ένα προγραμματισμένο διαγώνισμα στο ημερολόγιο: πότε γράφουν, ποια ύλη, πότε ειδοποιούνται.</summary>
public sealed class ScheduledExam : INotifyPropertyChanged
{
    private string _section = string.Empty;
    private string _course = string.Empty;
    private string _kind = "Διαγώνισμα";
    private DateTime _date = DateTime.Today.AddDays(30);
    private string _time = "08:15";
    private DateTime _notifyBy = DateTime.Today;
    private bool _notifyByManual;
    private string _syllabus = string.Empty;
    private string _notes = string.Empty;
    private bool _studentsNotified;
    private bool _copiesReady;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Section { get => _section; set => Set(ref _section, value ?? string.Empty); }
    public string Course { get => _course; set => Set(ref _course, value ?? string.Empty); }
    public string Kind { get => _kind; set => Set(ref _kind, value ?? "Διαγώνισμα"); }
    public DateTime Date { get => _date; set => Set(ref _date, value.Date); }

    /// <summary>Ώρα έναρξης «ΩΩ:ΛΛ» (προαιρετική).</summary>
    public string Time { get => _time; set => Set(ref _time, value ?? string.Empty); }

    /// <summary>Ως πότε πρέπει να έχουν ειδοποιηθεί οι μαθητές και να έχουν την ύλη.</summary>
    public DateTime NotifyBy { get => _notifyBy; set => Set(ref _notifyBy, value.Date); }

    /// <summary>Ο χρήστης όρισε μόνος του την προθεσμία ειδοποίησης (δεν ξαναϋπολογίζεται σε μετάθεση).</summary>
    public bool NotifyByManual { get => _notifyByManual; set => Set(ref _notifyByManual, value); }

    public string Syllabus { get => _syllabus; set => Set(ref _syllabus, value ?? string.Empty); }
    public string Notes { get => _notes; set => Set(ref _notes, value ?? string.Empty); }
    public bool StudentsNotified { get => _studentsNotified; set => Set(ref _studentsNotified, value); }
    public bool CopiesReady { get => _copiesReady; set => Set(ref _copiesReady, value); }

    /// <summary>Σύνδεση με αρχείο διαγωνίσματος του ExamBuilder (προαιρετική).</summary>
    public Guid? ExamId { get; set; }
    public string? ExamFilePath { get; set; }

    /// <summary>Μεταθέσεις: «14/1/2027 → 21/1/2027 · λόγος».</summary>
    public List<string> History { get; set; } = new();

    /// <summary>Ραντεβού στο Outlook ανά είδος υπενθύμισης (EntryID).</summary>
    public Dictionary<string, string> OutlookIds { get; set; } = new();

    /// <summary>Αυξάνεται σε κάθε αλλαγή (SEQUENCE στο .ics).</summary>
    public int Revision { get; set; }

    public string Display => string.IsNullOrWhiteSpace(Course) ? Section : $"{Section} · {Course}";
    public string ShortDisplay => string.IsNullOrWhiteSpace(Section) ? Course : Section;

    public TimeSpan? StartTime =>
        TimeSpan.TryParse(Time, System.Globalization.CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1) ? t : null;

    public ScheduledExam Clone()
    {
        var copy = (ScheduledExam)MemberwiseClone();
        copy.PropertyChanged = null;
        copy.History = new List<string>(History);
        copy.OutlookIds = new Dictionary<string, string>(OutlookIds);
        return copy;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (name is nameof(Section) or nameof(Course))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShortDisplay)));
        }
    }
}

/// <summary>Προθεσμίες υπενθυμίσεων (ίδιες για όλα τα διαγωνίσματα).</summary>
public sealed class ScheduleSettings
{
    /// <summary>Ειδοποίηση μαθητών: τόσοι μήνες και μέρες πριν από το διαγώνισμα (14/1 → 14/12).</summary>
    public int NotifyMonthsBefore { get; set; } = 1;
    public int NotifyDaysBefore { get; set; }

    /// <summary>Προετοιμασία ύλης/φωτοτυπιών: τόσες μέρες πριν από την προθεσμία ειδοποίησης.</summary>
    public int PrepDaysBeforeNotify { get; set; } = 5;

    /// <summary>Φωτοτυπίες θεμάτων: τόσες μέρες πριν από το διαγώνισμα.</summary>
    public int PrintDaysBefore { get; set; } = 3;

    /// <summary>Ώρα όλων των υπενθυμίσεων και της πρωινής της ημέρας («ΩΩ:ΛΛ»).</summary>
    public string ReminderTime { get; set; } = "07:30";

    public bool WindowsNotifications { get; set; } = true;
    public bool OutlookSync { get; set; } = true;

    public TimeSpan ReminderTimeOfDay =>
        TimeSpan.TryParse(ReminderTime, System.Globalization.CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1)
            ? t : new TimeSpan(7, 30, 0);
}

public sealed class ScheduleData
{
    public ScheduleSettings Settings { get; set; } = new();
    public List<ScheduledExam> Entries { get; set; } = new();
}

public enum ReminderKind { Prep, Notify, Print, ExamDay }

/// <summary>Μία υπενθύμιση: εμφανίζεται από <see cref="Due"/> και όσο δεν έχει περάσει το <see cref="Expires"/>.</summary>
public sealed record Reminder(Guid EntryId, ReminderKind Kind, DateTime Due, DateTime Expires, string Title, string Body)
{
    public string Key => $"{EntryId:N}:{Kind}:{Due:yyyyMMddHHmm}";
}
