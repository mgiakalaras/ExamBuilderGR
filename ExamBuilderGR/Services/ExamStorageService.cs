using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExamBuilderGR.Models;

namespace ExamBuilderGR.Services;

public sealed class ExamStorageService
{
    private readonly JsonSerializerOptions _options = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public string RootFolder { get; }
    public string ExamsFolder { get; }
    public string BackupsFolder { get; }
    public string SettingsFile { get; }

    public ExamStorageService()
    {
        RootFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ExamBuilder GR");
        ExamsFolder = Path.Combine(RootFolder, "Διαγωνίσματα");
        BackupsFolder = Path.Combine(RootFolder, "Αντίγραφα Ασφαλείας");
        SettingsFile = Path.Combine(RootFolder, "school-settings.json");
        Directory.CreateDirectory(ExamsFolder);
        Directory.CreateDirectory(BackupsFolder);
    }

    public string RecoveryFolder => Path.Combine(RootFolder, "Ανάκτηση");
    private string RecoveryExamFile => Path.Combine(RecoveryFolder, "autosave.exam.json");
    private string RecoveryInfoFile => Path.Combine(RecoveryFolder, "autosave.info.json");

    /// <summary>
    /// Προτεινόμενη διαδρομή για διαγώνισμα που δεν έχει αποθηκευτεί ποτέ.
    /// Δεν επιστρέφει ποτέ αρχείο που ανήκει σε άλλο διαγώνισμα: αν το όνομα υπάρχει ήδη,
    /// προστίθεται (2), (3) κ.λπ.
    /// </summary>
    public string GetSuggestedExamPath(ExamDocument exam, SchoolProfile school)
    {
        ArgumentNullException.ThrowIfNull(exam);
        ArgumentNullException.ThrowIfNull(school);

        var folder = GetSchoolYearFolder(school);
        Directory.CreateDirectory(folder);

        var baseName = GetSuggestedFileStem(exam);
        var path = Path.Combine(folder, baseName + ".exam.json");
        for (var counter = 2; File.Exists(path) && !FileBelongsToExam(path, exam.Id); counter++)
            path = Path.Combine(folder, $"{baseName} ({counter}).exam.json");
        return path;
    }

    public string GetSchoolYearFolder(SchoolProfile school)
    {
        var schoolYear = string.IsNullOrWhiteSpace(school.SchoolYear) ? "Χωρίς σχολικό έτος" : school.SchoolYear;
        return Path.Combine(ExamsFolder, Sanitize(schoolYear));
    }

    public static string GetSuggestedFileStem(ExamDocument exam)
    {
        var subject = string.IsNullOrWhiteSpace(exam.Subject) ? "Μάθημα" : exam.Subject;
        var grade = string.IsNullOrWhiteSpace(exam.Grade) ? "Τάξη" : exam.Grade;
        var title = string.IsNullOrWhiteSpace(exam.Title) ? "Διαγώνισμα" : exam.Title;
        return $"{exam.ExamDate:yyyy-MM-dd}_{Sanitize(subject)}_{Sanitize(grade)}_{Sanitize(title)}";
    }

    /// <summary>
    /// Αποθηκεύει με ασφάλεια: γράφει πρώτα προσωρινό αρχείο και μετά το μετακινεί στη θέση του,
    /// ώστε μια διακοπή ρεύματος ή ένα σφάλμα να μην αφήσει μισογραμμένο αρχείο.
    /// </summary>
    public async Task SaveExamToPathAsync(ExamDocument exam, string path)
    {
        ArgumentNullException.ThrowIfNull(exam);
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Δεν ορίστηκε αρχείο.", nameof(path));

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        exam.UpdatedAt = DateTime.Now;

        var tempPath = path + ".tmp";
        await File.WriteAllTextAsync(tempPath, JsonSerializer.Serialize(exam, _options));
        File.Move(tempPath, path, overwrite: true);
    }

    public bool FileBelongsToExam(string path, Guid examId)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "Id", StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String &&
                    Guid.TryParse(property.Value.GetString(), out var id))
                    return id == examId;
            }
        }
        catch
        {
            // Μη αναγνώσιμο αρχείο: θεωρείται ξένο ώστε να μη γραφτεί από πάνω.
        }

        return false;
    }

    public sealed record RecoveryInfo(string? OriginalPath, DateTime SavedAt);

    public async Task WriteRecoveryAsync(ExamDocument exam, string? originalPath)
    {
        Directory.CreateDirectory(RecoveryFolder);
        var tempPath = RecoveryExamFile + ".tmp";
        await File.WriteAllTextAsync(tempPath, JsonSerializer.Serialize(exam, _options));
        File.Move(tempPath, RecoveryExamFile, overwrite: true);
        await File.WriteAllTextAsync(RecoveryInfoFile,
            JsonSerializer.Serialize(new RecoveryInfo(originalPath, DateTime.Now), _options));
    }

    public async Task<(ExamDocument Exam, RecoveryInfo Info)?> TryReadRecoveryAsync()
    {
        try
        {
            if (!File.Exists(RecoveryExamFile)) return null;
            var exam = await LoadExamAsync(RecoveryExamFile);
            RecoveryInfo info = new(null, File.GetLastWriteTime(RecoveryExamFile));
            if (File.Exists(RecoveryInfoFile))
            {
                var json = await File.ReadAllTextAsync(RecoveryInfoFile);
                info = JsonSerializer.Deserialize<RecoveryInfo>(json, _options) ?? info;
            }
            return (exam, info);
        }
        catch
        {
            return null;
        }
    }

    public void ClearRecovery()
    {
        try
        {
            if (File.Exists(RecoveryExamFile)) File.Delete(RecoveryExamFile);
            if (File.Exists(RecoveryInfoFile)) File.Delete(RecoveryInfoFile);
        }
        catch
        {
            // Αν δεν σβηστεί τώρα, θα αντικατασταθεί στην επόμενη αυτόματη αποθήκευση.
        }
    }

    public async Task<ExamDocument> LoadExamAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Δεν επιλέχθηκε αρχείο.", nameof(path));
        if (!File.Exists(path)) throw new FileNotFoundException("Το αρχείο διαγωνίσματος δεν βρέθηκε.", path);

        var json = await File.ReadAllTextAsync(path);
        var exam = JsonSerializer.Deserialize<ExamDocument>(json, _options)
                   ?? throw new InvalidDataException("Το αρχείο δεν περιέχει έγκυρο διαγώνισμα.");
        NormalizeExam(exam);
        return exam;
    }

    public async Task SaveSchoolAsync(SchoolProfile school)
    {
        ArgumentNullException.ThrowIfNull(school);
        Directory.CreateDirectory(RootFolder);
        await File.WriteAllTextAsync(SettingsFile, JsonSerializer.Serialize(school, _options));
    }

    public async Task<SchoolProfile> LoadSchoolAsync()
    {
        if (!File.Exists(SettingsFile)) return new SchoolProfile();

        try
        {
            var json = await File.ReadAllTextAsync(SettingsFile);
            return JsonSerializer.Deserialize<SchoolProfile>(json, _options) ?? new SchoolProfile();
        }
        catch (JsonException)
        {
            return new SchoolProfile();
        }
    }

    public async Task<string> CreateBackupAsync()
    {
        Directory.CreateDirectory(RootFolder);
        Directory.CreateDirectory(BackupsFolder);

        var backupPath = Path.Combine(BackupsFolder,
            $"ExamBuilderGR_Backup_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.zip");

        await using var output = new FileStream(backupPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: false);

        foreach (var file in Directory.EnumerateFiles(RootFolder, "*", SearchOption.AllDirectories))
        {
            if (file.StartsWith(BackupsFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;

            var relativePath = Path.GetRelativePath(RootFolder, file);
            var entry = archive.CreateEntry(relativePath, CompressionLevel.Optimal);
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            await using var entryStream = entry.Open();
            await input.CopyToAsync(entryStream);
        }

        return backupPath;
    }

    private static void NormalizeExam(ExamDocument exam)
    {
        foreach (var section in exam.Sections)
            foreach (var question in section.Questions)
                question.NormalizeLegacyStructures();
    }

    private static string Sanitize(string value)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) value = value.Replace(c, '-');
        var cleaned = string.Join("-", value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(cleaned) ? "Χωρίς-τίτλο" : cleaned;
    }
}
