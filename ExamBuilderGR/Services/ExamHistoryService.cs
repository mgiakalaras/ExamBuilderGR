using System.Globalization;
using System.IO;
using System.Text.Json;
using ExamBuilderGR.Models;

namespace ExamBuilderGR.Services;

/// <summary>Μία γραμμή του ιστορικού: τα βασικά στοιχεία ενός αποθηκευμένου διαγωνίσματος/εργασίας.</summary>
public sealed class ExamHistoryEntry
{
    public string FilePath { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Subject { get; init; } = string.Empty;
    public string Grade { get; init; } = string.Empty;
    public string ClassSection { get; init; } = string.Empty;
    public DateTime Date { get; init; }
    public DateTime UpdatedAt { get; init; }
    public AssessmentKind Kind { get; init; }
    public decimal TotalPoints { get; init; }
    public int MaxPoints { get; init; } = 100;
    public GradebookLink? Gradebook { get; init; }
    public string SchoolYearFolder { get; init; } = string.Empty;

    public string KindLabel => AssessmentKinds.Label(Kind);
    public string DisplayDate => Date.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("el-GR"));
    public string Course => Gradebook?.CourseName is { Length: > 0 } name ? name : Subject;
    public string Section => Gradebook?.SectionName is { Length: > 0 } name ? name : ClassSection;
    public string Term => Gradebook?.TermNumber is int term ? $"{term}ο" : "—";
    public string Year => Gradebook?.YearLabel is { Length: > 0 } year ? year : SchoolYearFolder;
    public bool InGradebook => Gradebook?.AssessmentId is not null;
    public string GradebookMark => InGradebook ? "✓" : Gradebook is null ? string.Empty : "συνδεδεμένο";
}

public static class AssessmentKinds
{
    public static string Label(AssessmentKind kind) => kind switch
    {
        AssessmentKind.Test => "Τεστ",
        AssessmentKind.Project => "Εργασία τετραμήνου",
        AssessmentKind.FinalExam => "Γραπτή εξέταση",
        _ => "Διαγώνισμα"
    };
}

/// <summary>
/// Ιστορικό: διαβάζει όλα τα αρχεία .exam.json στον φάκελο διαγωνισμάτων (και τα πρόσφατα αρχεία
/// από άλλους φακέλους) και κρατά μόνο τα στοιχεία που χρειάζεται η λίστα.
/// </summary>
public static class ExamHistoryService
{
    public static List<ExamHistoryEntry> Load(string examsFolder, IEnumerable<string> extraFiles)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(examsFolder))
            foreach (var file in Directory.EnumerateFiles(examsFolder, "*.exam.json", SearchOption.AllDirectories))
                files.Add(Path.GetFullPath(file));
        foreach (var file in extraFiles)
            if (File.Exists(file)) files.Add(Path.GetFullPath(file));

        var entries = new List<ExamHistoryEntry>();
        foreach (var file in files)
        {
            var entry = TryRead(file, examsFolder);
            if (entry is not null) entries.Add(entry);
        }

        return entries.OrderByDescending(e => e.Date).ThenByDescending(e => e.UpdatedAt).ToList();
    }

    private static ExamHistoryEntry? TryRead(string file, string examsFolder)
    {
        try
        {
            using var stream = File.OpenRead(file);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var kind = AssessmentKind.Exam;
            if (TryGet(root, "Kind", out var kindElement))
            {
                if (kindElement.ValueKind == JsonValueKind.String && Enum.TryParse<AssessmentKind>(kindElement.GetString(), true, out var parsed))
                    kind = parsed;
                else if (kindElement.ValueKind == JsonValueKind.Number)
                    kind = (AssessmentKind)kindElement.GetInt32();
            }

            decimal total = 0m;
            if (kind == AssessmentKind.Project && TryGet(root, "Rubric", out var rubric) && rubric.ValueKind == JsonValueKind.Array)
            {
                foreach (var criterion in rubric.EnumerateArray()) total += Number(criterion, "Points");
            }
            else if (TryGet(root, "Sections", out var sections) && sections.ValueKind == JsonValueKind.Array)
            {
                foreach (var section in sections.EnumerateArray())
                    if (TryGet(section, "Questions", out var questions) && questions.ValueKind == JsonValueKind.Array)
                        foreach (var question in questions.EnumerateArray()) total += Number(question, "Points");
            }

            GradebookLink? link = null;
            if (TryGet(root, "Gradebook", out var gradebook) && gradebook.ValueKind == JsonValueKind.Object)
                link = gradebook.Deserialize<GradebookLink>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            var relative = Path.GetRelativePath(examsFolder, file);
            var yearFolder = relative.Contains(Path.DirectorySeparatorChar) && !relative.StartsWith("..", StringComparison.Ordinal)
                ? relative.Split(Path.DirectorySeparatorChar)[0].Replace('-', ' ')
                : string.Empty;

            var maxPoints = (int)Number(root, "MaxPoints");
            return new ExamHistoryEntry
            {
                FilePath = file,
                Title = Text(root, "Title"),
                Subject = Text(root, "Subject"),
                Grade = Text(root, "Grade"),
                ClassSection = Text(root, "ClassSection"),
                Date = Date(root, "ExamDate") ?? File.GetLastWriteTime(file),
                UpdatedAt = Date(root, "UpdatedAt") ?? File.GetLastWriteTime(file),
                Kind = kind,
                TotalPoints = total,
                MaxPoints = maxPoints <= 0 ? 100 : maxPoints,
                Gradebook = link,
                SchoolYearFolder = yearFolder
            };
        }
        catch
        {
            return null; // κατεστραμμένο ή ξένο αρχείο: δεν εμφανίζεται
        }
    }

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string Text(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static decimal Number(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) ? number : 0m;

    private static DateTime? Date(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetDateTime(out var date) ? date : null;
}
