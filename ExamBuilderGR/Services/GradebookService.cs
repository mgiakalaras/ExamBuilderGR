using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExamBuilderGR.Models;
using Microsoft.Data.Sqlite;

namespace ExamBuilderGR.Services;

public sealed record GbTerm(int Id, int YearId, int Number, bool IsLocked)
{
    public string Label => $"{Number}ο τετράμηνο{(IsLocked ? " (κλειδωμένο)" : string.Empty)}";
}

/// <summary>Μία ανάθεση του GradeBook: μάθημα × τμήμα σε σχολική χρονιά.</summary>
public sealed record GbTeaching(
    int TeachingId,
    int CourseId,
    string CourseName,
    int SectionId,
    string SectionName,
    string GradeLevelName,
    int YearId,
    string YearLabel,
    bool YearIsActive,
    int SchoolId,
    string SchoolName)
{
    public string Display => $"{SectionName} · {CourseName}";
}

public sealed record GbCriterion(int Id, string Name, decimal Weight, bool IsEnabled)
{
    public string Display => $"{Name} (συντ. {Weight.ToString("0.##", CultureInfo.GetCultureInfo("el-GR"))})";
}

public sealed record GbCatalog(IReadOnlyList<GbTeaching> Teachings, IReadOnlyList<GbTerm> Terms);

public class GradebookException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Η βάση έχει κωδικό και δεν έχει ξεκλειδωθεί ακόμη σε αυτή τη συνεδρία.</summary>
public sealed class GradebookLockedException(string message) : GradebookException(message);

/// <summary>
/// Σύνδεση με τη βάση του GradeBook GR (SQLite / SQLCipher).
/// • Βάση με κωδικό: το κλειδί της βάσης φυλάσσεται στο security.json τυλιγμένο με τον κωδικό
///   (PBKDF2-SHA256 + AES-GCM, όπως στο GradeBook). Ο κωδικός ζητείται μία φορά και το κλειδί
///   κρατιέται μόνο στη μνήμη μέχρι να κλείσει η εφαρμογή· δεν αποθηκεύεται πουθενά.
/// • Εγγραφές: μόνο προσθήκη/ενημέρωση αξιολόγησης σε κριτήριο, με ημερήσιο αντίγραφο ασφαλείας πριν
///   από την πρώτη εγγραφή της ημέρας.
/// </summary>
public static class GradebookService
{
    private const string SecurityFileName = "security.json";
    private static readonly Dictionary<string, byte[]> UnlockedKeys = new(StringComparer.OrdinalIgnoreCase);

    public static string DefaultDatabasePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GradeBook GR", "gradebook.db");

    /// <summary>
    /// Η βάση: μέσα στο Teachdock πάντα αυτή του GradeBook της σουίτας (Apps\GradeBookGR\Data),
    /// αλλιώς η ρυθμισμένη από τον χρήστη, αλλιώς η προεπιλεγμένη του GradeBook GR.
    /// </summary>
    public static string ResolvePath(string? configured) =>
        SuiteDatabasePath ?? (!string.IsNullOrWhiteSpace(configured) ? configured : DefaultDatabasePath);

    /// <summary>Η βάση του GradeBook GR όταν και οι δύο εφαρμογές τρέχουν μέσα στο Teachdock (Apps\ExamBuilderGR δίπλα σε Apps\GradeBookGR).</summary>
    public static string? SuiteDatabasePath
    {
        get
        {
            var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "GradeBookGR", "Data", "gradebook.db"));
            return File.Exists(path) ? path : null;
        }
    }

    // ------------------------------------------------------------------ κωδικός

    public static bool IsProtected(string databasePath) => File.Exists(SecurityFile(databasePath));

    public static bool IsUnlocked(string databasePath) =>
        !IsProtected(databasePath) || UnlockedKeys.ContainsKey(Path.GetFullPath(databasePath));

    /// <summary>Ξεκλειδώνει τη βάση με τον κωδικό του GradeBook. Επιστρέφει false για λάθος κωδικό.</summary>
    public static bool TryUnlock(string databasePath, string password)
    {
        var key = UnwrapKey(SecurityFile(databasePath), password);
        if (key is null) return false;

        UnlockedKeys[Path.GetFullPath(databasePath)] = key;
        try
        {
            using var _ = Open(databasePath, readOnly: true);
            return true;
        }
        catch
        {
            UnlockedKeys.Remove(Path.GetFullPath(databasePath));
            throw;
        }
    }

    /// <summary>Ξεκλείδωμα με το κλειδί που έδωσε το Teachdock (χωρίς κωδικό). false = το κλειδί δεν ανοίγει τη βάση.</summary>
    public static bool TryUseKey(string databasePath, byte[] key)
    {
        if (!IsProtected(databasePath)) return true;
        UnlockedKeys[Path.GetFullPath(databasePath)] = key.ToArray();
        try
        {
            using var _ = Open(databasePath, readOnly: true);
            return true;
        }
        catch (Exception ex) when (ex is GradebookException or SqliteException)
        {
            UnlockedKeys.Remove(Path.GetFullPath(databasePath));
            return false;
        }
    }

    private static string SecurityFile(string databasePath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(databasePath)) ?? string.Empty, SecurityFileName);

    private sealed record Wrap(string Salt, string Nonce, string Tag, string Data);
    private sealed record KeyFile(int V, string Kdf, int Iter, Wrap Pw, Wrap Rk);

    private static byte[]? UnwrapKey(string securityFile, string password)
    {
        KeyFile? keyFile;
        try
        {
            keyFile = JsonSerializer.Deserialize<KeyFile>(File.ReadAllText(securityFile));
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            throw new GradebookException("Το αρχείο κλειδιού του GradeBook (security.json) δεν διαβάστηκε.", ex);
        }

        if (keyFile?.Pw is null || keyFile.Iter <= 0)
            throw new GradebookException("Το αρχείο κλειδιού του GradeBook (security.json) είναι κατεστραμμένο.");

        try
        {
            var wrap = keyFile.Pw;
            var data = Convert.FromBase64String(wrap.Data);
            var kek = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), Convert.FromBase64String(wrap.Salt),
                keyFile.Iter, HashAlgorithmName.SHA256, 32);
            var key = new byte[data.Length];
            using var aes = new AesGcm(kek, 16);
            aes.Decrypt(Convert.FromBase64String(wrap.Nonce), data, Convert.FromBase64String(wrap.Tag), key);
            return key;
        }
        catch (AuthenticationTagMismatchException)
        {
            return null; // λάθος κωδικός
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or CryptographicException)
        {
            throw new GradebookException("Το αρχείο κλειδιού του GradeBook (security.json) είναι κατεστραμμένο.", ex);
        }
    }

    // ------------------------------------------------------------------ ανάγνωση

    public static GbCatalog LoadCatalog(string databasePath)
    {
        using var connection = Open(databasePath, readOnly: true);

        var teachings = new List<GbTeaching>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT t.Id, c.Id, c.Name, s.Id, s.Name, IFNULL(gl.Name, ''),
                       y.Id, y.Label, y.Status, sc.Id, sc.Name
                FROM Teachings t
                JOIN Courses c      ON c.Id = t.CourseId
                JOIN Sections s     ON s.Id = t.SectionId
                LEFT JOIN GradeLevels gl ON gl.Id = s.GradeLevelId
                JOIN SchoolYears y  ON y.Id = s.SchoolYearId
                JOIN Schools sc     ON sc.Id = y.SchoolId
                ORDER BY sc.Name, y.StartDate DESC, s.Name, c.Name
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                teachings.Add(new GbTeaching(
                    reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2),
                    reader.GetInt32(3), reader.GetString(4), reader.GetString(5),
                    reader.GetInt32(6), reader.GetString(7), reader.GetInt32(8) == 0,
                    reader.GetInt32(9), reader.GetString(10)));
            }
        }

        var terms = new List<GbTerm>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Id, SchoolYearId, Number, IsLocked FROM Terms ORDER BY SchoolYearId, Number";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                terms.Add(new GbTerm(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3) != 0));
        }

        return new GbCatalog(teachings, terms);
    }

    public static IReadOnlyList<GbCriterion> LoadCriteria(string databasePath, int teachingId, int termId)
    {
        using var connection = Open(databasePath, readOnly: true);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Name, Weight, IsEnabled FROM Criteria
            WHERE TeachingId = $teaching AND TermId = $term
            ORDER BY "Order", Id
            """;
        command.Parameters.AddWithValue("$teaching", teachingId);
        command.Parameters.AddWithValue("$term", termId);

        var list = new List<GbCriterion>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            decimal.TryParse(reader.GetValue(2)?.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var weight);
            list.Add(new GbCriterion(reader.GetInt32(0), reader.GetString(1), weight, reader.GetInt32(3) != 0));
        }
        return list;
    }

    /// <summary>Το κριτήριο που ταιριάζει στο είδος: «Εργασία» για εργασία τετραμήνου, «Διαγώνισμα/Τεστ/Γραπτά» αλλιώς.</summary>
    public static GbCriterion? SuggestCriterion(IEnumerable<GbCriterion> criteria, AssessmentKind kind)
    {
        string[] hints = kind switch
        {
            AssessmentKind.Project => ["εργασ", "project", "συνθετ"],
            AssessmentKind.Test => ["τεστ", "ολιγόλεπτ", "ολιγολεπτ", "διαγων", "γραπτ"],
            _ => ["διαγων", "γραπτ", "τεστ", "εξέτασ", "εξετασ"]
        };

        var enabled = criteria.Where(c => c.IsEnabled).ToList();
        foreach (var hint in hints)
        {
            var match = enabled.FirstOrDefault(c => c.Name.Contains(hint, StringComparison.CurrentCultureIgnoreCase));
            if (match is not null) return match;
        }
        return null;
    }

    public static bool AssessmentExists(string databasePath, int assessmentId)
    {
        using var connection = Open(databasePath, readOnly: true);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM Assessments WHERE Id = $id";
        command.Parameters.AddWithValue("$id", assessmentId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    // ------------------------------------------------------------------ εγγραφή

    /// <summary>
    /// Προσθέτει αξιολόγηση σε κριτήριο του GradeBook, έτοιμη για βαθμούς.
    /// Επιστρέφει το Id της νέας αξιολόγησης και το αντίγραφο ασφαλείας της ημέρας.
    /// </summary>
    public static (int AssessmentId, string BackupPath) AddAssessment(
        string databasePath, int criterionId, string title, DateTime date, decimal weight)
    {
        var backupPath = EnsureDailyBackup(databasePath);

        using var connection = Open(databasePath, readOnly: false);
        EnsureAssessmentSchema(connection);

        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO Assessments (CriterionId, Title, Date, Weight, CreatedAt, UpdatedAt)
            VALUES ($criterion, $title, $date, $weight, $now, $now);
            SELECT last_insert_rowid();
            """;
        // Ίδια μορφή με το EF Core του GradeBook: DateOnly → yyyy-MM-dd, decimal → κείμενο, DateTime (UTC) → ISO.
        command.Parameters.AddWithValue("$criterion", criterionId);
        command.Parameters.AddWithValue("$title", title.Trim());
        command.Parameters.AddWithValue("$date", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$weight", weight.ToString("0.0###", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$now", UtcNowText());

        var id = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        transaction.Commit();
        return (id, backupPath);
    }

    /// <summary>Κρατά τον τίτλο και την ημερομηνία της αξιολόγησης στο GradeBook ίδια με το διαγώνισμα.</summary>
    public static bool UpdateAssessment(string databasePath, int assessmentId, string title, DateTime date)
    {
        EnsureDailyBackup(databasePath);

        using var connection = Open(databasePath, readOnly: false);
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE Assessments SET Title = $title, Date = $date, UpdatedAt = $now
            WHERE Id = $id AND (Title <> $title OR IFNULL(Date, '') <> $date)
            """;
        command.Parameters.AddWithValue("$id", assessmentId);
        command.Parameters.AddWithValue("$title", title.Trim());
        command.Parameters.AddWithValue("$date", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$now", UtcNowText());
        return command.ExecuteNonQuery() > 0;
    }

    // ------------------------------------------------------------------ βοηθητικά

    private static string UtcNowText() =>
        DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);

    private static SqliteConnection Open(string databasePath, bool readOnly)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
            throw new GradebookException(
                $"Δεν βρέθηκε η βάση του GradeBook GR:\n{databasePath}\n\nΆνοιξε μία φορά το GradeBook ή διάλεξε τη βάση χειροκίνητα (φορητό GradeBook: φάκελος Data δίπλα στο GradeBookGR.exe).");

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            Pooling = false
        };

        if (IsProtected(databasePath))
        {
            if (!UnlockedKeys.TryGetValue(Path.GetFullPath(databasePath), out var key))
                throw new GradebookLockedException("Η βάση του GradeBook GR έχει κωδικό.");
            builder.Password = $"x'{Convert.ToHexString(key)}'"; // ακατέργαστο κλειδί SQLCipher, όπως στο GradeBook
        }

        var connection = new SqliteConnection(builder.ToString());
        try
        {
            connection.Open();
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA busy_timeout = 5000;";
                pragma.ExecuteNonQuery();
            }

            using var probe = connection.CreateCommand();
            probe.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Teachings'";
            if (Convert.ToInt32(probe.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                throw new GradebookException("Το αρχείο δεν είναι βάση του GradeBook GR.");
            return connection;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 26)
        {
            connection.Dispose();
            throw new GradebookException("Η βάση του GradeBook GR δεν άνοιξε (λάθος κλειδί ή κατεστραμμένο αρχείο).", ex);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
            connection.Dispose();
            throw new GradebookException("Η βάση του GradeBook GR είναι απασχολημένη. Δοκίμασε ξανά σε λίγο.", ex);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void EnsureAssessmentSchema(SqliteConnection connection)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(Assessments)";
        using var reader = command.ExecuteReader();
        while (reader.Read()) columns.Add(reader.GetString(1));

        string[] required = ["Id", "CriterionId", "Title", "Date", "Weight", "CreatedAt", "UpdatedAt"];
        var missing = required.Where(c => !columns.Contains(c)).ToList();
        if (missing.Count > 0)
            throw new GradebookException(
                "Η έκδοση του GradeBook GR δεν είναι συμβατή με την προσθήκη αξιολόγησης " +
                $"(λείπουν: {string.Join(", ", missing)}). Δεν έγινε καμία αλλαγή.");
    }

    /// <summary>
    /// Ένα αντίγραφο ασφαλείας ανά ημέρα, πριν από την πρώτη εγγραφή. Γίνεται με το backup API της SQLite,
    /// οπότε είναι συνεπές ακόμη κι αν το GradeBook είναι ανοιχτό, και κρυπτογραφημένο με το ίδιο κλειδί.
    /// </summary>
    private static string EnsureDailyBackup(string databasePath)
    {
        var dataDir = Path.GetDirectoryName(Path.GetFullPath(databasePath))!;
        var backupDir = Path.Combine(dataDir, "Backups");
        Directory.CreateDirectory(backupDir);
        var backupPath = Path.Combine(backupDir, $"before-exambuilder_{DateTime.Now:yyyy-MM-dd}.db");
        if (File.Exists(backupPath) && new FileInfo(backupPath).Length > 0) return backupPath;

        using var source = Open(databasePath, readOnly: true);
        var target = new SqliteConnectionStringBuilder { DataSource = backupPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false };
        if (IsProtected(databasePath) && UnlockedKeys.TryGetValue(Path.GetFullPath(databasePath), out var key))
            target.Password = $"x'{Convert.ToHexString(key)}'";

        using (var destination = new SqliteConnection(target.ToString()))
        {
            destination.Open();
            source.BackupDatabase(destination);
        }

        if (!File.Exists(backupPath) || new FileInfo(backupPath).Length == 0)
            throw new GradebookException("Δεν δημιουργήθηκε αντίγραφο ασφαλείας της βάσης· δεν έγινε καμία αλλαγή.");
        return backupPath;
    }
}
