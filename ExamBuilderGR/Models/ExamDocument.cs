using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace ExamBuilderGR.Models;

public sealed class ExamDocument : INotifyPropertyChanged
{
    private string _title = "1ο Διαγώνισμα ΑΕΠΠ";
    private string _subject = "ΑΕΠΠ";
    private string _grade = "Γ' Λυκείου";
    private string _classSection = string.Empty;
    private string _orientation = "Οικονομίας και Πληροφορικής";
    private DateTime _examDate = DateTime.Today;
    private int _durationMinutes = 180;
    private string _instructions = "Να απαντήσετε σε όλα τα θέματα. Οι απαντήσεις να είναι σαφείς και τεκμηριωμένες.";
    private bool _generateAnswerKey;
    private int _maxPoints = 100;
    private int _groupCount = 1;
    private ObservableCollection<ExamSection> _sections = new();
    private AssessmentKind _kind = AssessmentKind.Exam;
    private GradebookLink? _gradebook;
    private string _projectTopic = string.Empty;
    private string _projectDeliverables = string.Empty;
    private DateTime? _projectDueDate;
    private ObservableCollection<RubricCriterion> _rubric = new();

    public ExamDocument()
    {
        _sections.CollectionChanged += OnSectionsChanged;
        WireRubric(_rubric);
    }

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Subject { get => _subject; set => Set(ref _subject, value); }
    public string Grade { get => _grade; set => Set(ref _grade, value); }
    public string ClassSection { get => _classSection; set => Set(ref _classSection, value); }
    public string Orientation { get => _orientation; set => Set(ref _orientation, value); }
    public DateTime ExamDate { get => _examDate; set => Set(ref _examDate, value); }
    public int DurationMinutes { get => _durationMinutes; set => Set(ref _durationMinutes, Math.Max(0, value)); }
    public string Instructions { get => _instructions; set => Set(ref _instructions, value); }
    public bool GenerateAnswerKey { get => _generateAnswerKey; set => Set(ref _generateAnswerKey, value); }

    public ObservableCollection<ExamSection> Sections
    {
        get => _sections;
        set
        {
            if (ReferenceEquals(_sections, value)) return;
            _sections.CollectionChanged -= OnSectionsChanged;
            _sections = value ?? new ObservableCollection<ExamSection>();
            _sections.CollectionChanged += OnSectionsChanged;
            UpdatedAt = DateTime.Now;
            Raise();
            RefreshTotal();
        }
    }

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    /// <summary>Σε εργασία τετραμήνου οι μονάδες είναι το άθροισμα της ρουμπρίκας.</summary>
    public decimal TotalPoints => IsProject ? Rubric.Sum(c => c.Points) : Sections.Sum(s => s.TotalPoints);

    /// <summary>Είδος αξιολόγησης (διαγώνισμα, τεστ, εργασία τετραμήνου, γραπτή εξέταση).</summary>
    public AssessmentKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value) return;
            Set(ref _kind, value);
            Raise(nameof(IsProject));
            RefreshTotal();
        }
    }

    [JsonIgnore]
    public bool IsProject => Kind == AssessmentKind.Project;

    /// <summary>Σύνδεση με ανάθεση και τετράμηνο του GradeBook GR (προαιρετική).</summary>
    public GradebookLink? Gradebook { get => _gradebook; set => Set(ref _gradebook, value); }

    // ---------------- Εργασία τετραμήνου

    public string ProjectTopic { get => _projectTopic; set => Set(ref _projectTopic, value ?? string.Empty); }
    public string ProjectDeliverables { get => _projectDeliverables; set => Set(ref _projectDeliverables, value ?? string.Empty); }
    public DateTime? ProjectDueDate { get => _projectDueDate; set => Set(ref _projectDueDate, value); }

    public ObservableCollection<RubricCriterion> Rubric
    {
        get => _rubric;
        set
        {
            if (ReferenceEquals(_rubric, value)) return;
            UnwireRubric(_rubric);
            _rubric = value ?? new ObservableCollection<RubricCriterion>();
            WireRubric(_rubric);
            Raise();
            RefreshTotal();
        }
    }

    /// <summary>
    /// Κλίμακα βαθμολογίας του διαγωνίσματος (π.χ. 100 ή 20). Παλαιότερα αρχεία χωρίς το πεδίο θεωρούνται /100.
    /// </summary>
    public int MaxPoints { get => _maxPoints; set => Set(ref _maxPoints, value <= 0 ? 100 : value); }

    /// <summary>
    /// Πλήθος ομάδων (1 = χωρίς ομάδες, 2 = Α/Β, έως 4 = Α–Δ).
    /// </summary>
    public int GroupCount { get => _groupCount; set => Set(ref _groupCount, Math.Clamp(value, 1, 4)); }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshTotal() => Raise(nameof(TotalPoints));

    private void OnSectionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdatedAt = DateTime.Now;
        RefreshTotal();
    }

    private void WireRubric(ObservableCollection<RubricCriterion> rubric)
    {
        rubric.CollectionChanged += OnRubricChanged;
        foreach (var criterion in rubric) criterion.PropertyChanged += Criterion_PropertyChanged;
    }

    private void UnwireRubric(ObservableCollection<RubricCriterion> rubric)
    {
        rubric.CollectionChanged -= OnRubricChanged;
        foreach (var criterion in rubric) criterion.PropertyChanged -= Criterion_PropertyChanged;
    }

    private void OnRubricChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
            foreach (RubricCriterion criterion in e.OldItems) criterion.PropertyChanged -= Criterion_PropertyChanged;
        if (e.NewItems is not null)
            foreach (RubricCriterion criterion in e.NewItems) criterion.PropertyChanged += Criterion_PropertyChanged;
        UpdatedAt = DateTime.Now;
        Raise(nameof(Rubric));
        RefreshTotal();
    }

    private void Criterion_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdatedAt = DateTime.Now;
        Raise(nameof(Rubric));
        if (e.PropertyName == nameof(RubricCriterion.Points)) RefreshTotal();
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        UpdatedAt = DateTime.Now;
        Raise(name);
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
