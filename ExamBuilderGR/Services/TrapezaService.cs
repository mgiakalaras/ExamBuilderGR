using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace ExamBuilderGR.Services;

public sealed record TrapezaMaterial(int Id, string Name, int ViewOrder);
public sealed record TrapezaLesson(int Id, string Name, IReadOnlyList<TrapezaMaterial> Material);
public sealed record TrapezaClass(int Id, string Name, IReadOnlyList<TrapezaLesson> Lessons);
public sealed record TrapezaSchoolType(int Id, string Name, IReadOnlyList<TrapezaClass> Classes);
public sealed record TrapezaResource(string Kind, string Format, string FileName);

/// <summary>
/// Ένα θέμα της Τράπεζας Θεμάτων (όπως το επιστρέφει το δημόσιο API).
/// </summary>
public sealed class TrapezaItem
{
    public int Id { get; init; }
    public string Date { get; init; } = string.Empty;
    public int? Question { get; init; }
    public IReadOnlyList<TrapezaMaterial> Materials { get; init; } = [];
    public IReadOnlyList<TrapezaResource> Resources { get; init; } = [];

    public string QuestionLabel => Question is null ? "—" : $"Θέμα {Question}";
    public string DisplayDate => DateTime.TryParse(Date, out var date) ? date.ToString("dd/MM/yyyy") : Date;
    public string MaterialText => string.Join(" · ", Materials.OrderBy(m => m.ViewOrder).Select(m => m.Name));

    public bool HasStatementDoc => Has("Εκφώνηση", "doc");
    public bool HasStatementPdf => Has("Εκφώνηση", "pdf");
    public bool HasSolutionDoc => Has("Απάντηση", "doc");
    public bool HasSolutionPdf => Has("Απάντηση", "pdf");

    private bool Has(string kindPart, string format) =>
        Resources.Any(r => r.Kind.Contains(kindPart, StringComparison.OrdinalIgnoreCase) &&
                           r.Format.Equals(format, StringComparison.OrdinalIgnoreCase));
}

public enum TrapezaFileType
{
    StatementDoc = 0,
    StatementPdf = 1,
    SolutionPdf = 2,
    SolutionDoc = 4
}

public sealed class TrapezaUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Πρόσβαση στη δημόσια Τράπεζα Θεμάτων Διαβαθμισμένης Δυσκολίας του ΙΕΠ (trapeza.iep.edu.gr).
/// Χρησιμοποιεί τα ίδια δημόσια endpoints με τον ιστότοπο και κρατά τοπικό αντίγραφο (cache)
/// των αρχείων που κατέβηκαν, ώστε ένα θέμα να ξανανοίγει και χωρίς σύνδεση.
/// Τα αρχεία των θεμάτων διατίθενται μόνο σε συνδέσεις από την Ελλάδα.
/// </summary>
public sealed class TrapezaService
{
    public const string SourceUrl = "https://trapeza.iep.edu.gr/public/subjects.php";

    private const string ApiBase = "https://api.trapeza.registry.digitalschool.gov.gr/v1";
    private const string FilesBase = "https://subjects.draw.iep.edu.gr";

    private static readonly HttpClient Http = CreateClient();
    private static List<TrapezaSchoolType>? _treeCache;
    private static readonly Dictionary<string, (DateTime At, List<TrapezaItem> Items)> ItemsCache = new();

    public string CacheFolder { get; } = Path.Combine(AppPaths.DataRoot, "Τράπεζα Θεμάτων");

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"ExamBuilderGR/{AppInfo.Version}");
        return client;
    }

    // ------------------------------------------------------------------ δομή

    public async Task<IReadOnlyList<TrapezaSchoolType>> GetTreeAsync(bool forceRefresh = false)
    {
        if (!forceRefresh && _treeCache is not null) return _treeCache;

        var cacheFile = Path.Combine(CacheFolder, "tree.json");
        string json;
        try
        {
            json = await GetStringAsync($"{ApiBase}/public/school/type/tree");
            Directory.CreateDirectory(CacheFolder);
            await File.WriteAllTextAsync(cacheFile, json, Encoding.UTF8);
        }
        catch (TrapezaUnavailableException) when (File.Exists(cacheFile))
        {
            // Χωρίς σύνδεση: χρησιμοποιείται η τελευταία αποθηκευμένη δομή.
            json = await File.ReadAllTextAsync(cacheFile, Encoding.UTF8);
        }

        _treeCache = ParseTree(json);
        return _treeCache;
    }

    private static List<TrapezaSchoolType> ParseTree(string json)
    {
        using var document = JsonDocument.Parse(json);
        var result = new List<TrapezaSchoolType>();
        foreach (var type in Arr(document.RootElement, "school_types"))
        {
            var classes = new List<TrapezaClass>();
            foreach (var cls in Arr(type, "classes"))
            {
                var lessons = Arr(cls, "lessons")
                    .Select(lesson => new TrapezaLesson(
                        Int(lesson, "id"),
                        Str(lesson, "name").Trim(),
                        ParseMaterials(lesson)))
                    .ToList();
                classes.Add(new TrapezaClass(Int(cls, "id"), Str(cls, "name"), lessons));
            }
            result.Add(new TrapezaSchoolType(Int(type, "id"), Str(type, "name"), classes));
        }
        return result;
    }

    // ------------------------------------------------------------------ θέματα

    public async Task<IReadOnlyList<TrapezaItem>> GetItemsAsync(int typeId, int classId, int lessonId)
    {
        var key = $"{typeId}/{classId}/{lessonId}";
        if (ItemsCache.TryGetValue(key, out var cached) && DateTime.Now - cached.At < TimeSpan.FromHours(6))
            return cached.Items;

        var cacheFile = Path.Combine(CacheFolder, $"items_{typeId}_{classId}_{lessonId}.json");
        string json;
        try
        {
            json = await GetStringAsync(
                $"{ApiBase}/public/school/type/{typeId}/class/{classId}/subject/{lessonId}/items?up_to_last_chapter=false");
            Directory.CreateDirectory(CacheFolder);
            await File.WriteAllTextAsync(cacheFile, json, Encoding.UTF8);
        }
        catch (TrapezaUnavailableException) when (File.Exists(cacheFile))
        {
            json = await File.ReadAllTextAsync(cacheFile, Encoding.UTF8);
        }

        using var document = JsonDocument.Parse(json);
        var items = Arr(document.RootElement, "items")
            .Select(item => new TrapezaItem
            {
                Id = Int(item, "id"),
                Date = Str(item, "date"),
                Question = item.TryGetProperty("question", out var q) && q.ValueKind == JsonValueKind.Number ? q.GetInt32() : null,
                Materials = ParseMaterials(item),
                Resources = Arr(item, "resources")
                    .Select(r => new TrapezaResource(Str(r, "kind"), Str(r, "format"), Str(r, "fileName")))
                    .ToList()
            })
            .OrderByDescending(item => item.Date)
            .ThenBy(item => item.Id)
            .ToList();

        ItemsCache[key] = (DateTime.Now, items);
        return items;
    }

    // ------------------------------------------------------------------ αρχεία

    /// <summary>
    /// Κατεβάζει (ή διαβάζει από την cache) ένα αρχείο θέματος. Επιστρέφει null αν δεν υπάρχει.
    /// </summary>
    public async Task<byte[]?> GetFileAsync(int itemId, TrapezaFileType fileType)
    {
        var code = (int)fileType;
        var cacheFile = Path.Combine(CacheFolder, "Αρχεία", $"{itemId}-{code}.bin");
        if (File.Exists(cacheFile) && new FileInfo(cacheFile).Length > 0)
            return await File.ReadAllBytesAsync(cacheFile);

        var url = $"{FilesBase}/{itemId}-{code}?unique_identifier={itemId}&file_type={code}";
        HttpResponseMessage response;
        try
        {
            response = await Http.GetAsync(url);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new TrapezaUnavailableException(
                "Δεν ήταν δυνατή η σύνδεση με την Τράπεζα Θεμάτων. Έλεγξε τη σύνδεση στο διαδίκτυο.", ex);
        }

        using (response)
        {
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;

            var bytes = await response.Content.ReadAsByteArrayAsync();
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;

            // Η υπηρεσία απαντά με σελίδα HTML όταν η σύνδεση δεν είναι από την Ελλάδα.
            if (!response.IsSuccessStatusCode || mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                var text = Encoding.UTF8.GetString(bytes);
                if (text.Contains("χώρα", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("country", StringComparison.OrdinalIgnoreCase))
                    throw new TrapezaUnavailableException(
                        "Η Τράπεζα Θεμάτων δίνει τα αρχεία μόνο σε συνδέσεις από την Ελλάδα (π.χ. όχι μέσω VPN εξωτερικού).");

                throw new TrapezaUnavailableException(
                    $"Η Τράπεζα Θεμάτων δεν έδωσε το αρχείο (κωδ. {itemId}, HTTP {(int)response.StatusCode}).");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
            await File.WriteAllBytesAsync(cacheFile, bytes);
            return bytes;
        }
    }

    // ------------------------------------------------------------------ βοηθητικά

    private static async Task<string> GetStringAsync(string url)
    {
        try
        {
            using var response = await Http.GetAsync(url);
            if (!response.IsSuccessStatusCode)
                throw new TrapezaUnavailableException($"Η Τράπεζα Θεμάτων απάντησε με σφάλμα (HTTP {(int)response.StatusCode}).");
            return await response.Content.ReadAsStringAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new TrapezaUnavailableException(
                "Δεν ήταν δυνατή η σύνδεση με την Τράπεζα Θεμάτων. Έλεγξε τη σύνδεση στο διαδίκτυο.", ex);
        }
    }

    private static List<TrapezaMaterial> ParseMaterials(JsonElement element) =>
        Arr(element, "material")
            .Select(m => new TrapezaMaterial(Int(m, "id"), Str(m, "name").Trim(), Int(m, "vieworder")))
            .ToList();

    private static IEnumerable<JsonElement> Arr(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().ToList()
            : new List<JsonElement>();

    private static string Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : 0;
}
