using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ExamBuilderGR.Models;

/// <summary>Είδος αξιολόγησης. Η «Εργασία τετραμήνου» αντικαθιστά το γραπτό σε μαθήματα όπου αυτό δεν είναι υποχρεωτικό.</summary>
public enum AssessmentKind
{
    Exam = 0,
    Test = 1,
    Project = 2,
    FinalExam = 3
}

/// <summary>
/// Σύνδεση ενός διαγωνίσματος με ανάθεση (μάθημα × τμήμα) και τετράμηνο του GradeBook GR.
/// Κρατά και τα ονόματα, ώστε το ιστορικό να διαβάζεται και χωρίς πρόσβαση στη βάση.
/// </summary>
public sealed class GradebookLink
{
    public int SchoolId { get; set; }
    public string SchoolName { get; set; } = string.Empty;
    public int YearId { get; set; }
    public string YearLabel { get; set; } = string.Empty;
    public int? TermId { get; set; }
    public int? TermNumber { get; set; }
    public int TeachingId { get; set; }
    public int CourseId { get; set; }
    public string CourseName { get; set; } = string.Empty;
    public int SectionId { get; set; }
    public string SectionName { get; set; } = string.Empty;
    public string GradeLevelName { get; set; } = string.Empty;

    /// <summary>Η αξιολόγηση που δημιουργήθηκε στο GradeBook (αν έχει γίνει «Προσθήκη στο GradeBook»).</summary>
    public int? AssessmentId { get; set; }
    public string? CriterionName { get; set; }

    public string TermLabel => TermNumber is null ? "χωρίς τετράμηνο" : $"{TermNumber}ο τετράμηνο";
    public string Summary => $"{CourseName} · {SectionName} · {TermLabel} · {YearLabel}";
}

/// <summary>Κριτήριο αξιολόγησης εργασίας (ρουμπρίκα) με μονάδες.</summary>
public sealed class RubricCriterion : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _description = string.Empty;
    private decimal _points;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get => _name; set => Set(ref _name, value ?? string.Empty); }
    public string Description { get => _description; set => Set(ref _description, value ?? string.Empty); }
    public decimal Points { get => _points; set => Set(ref _points, Math.Max(0m, Math.Round(value, 2))); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
