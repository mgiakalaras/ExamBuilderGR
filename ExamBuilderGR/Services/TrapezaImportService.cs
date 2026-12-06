using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ExamBuilderGR.Models;

namespace ExamBuilderGR.Services;

public enum TrapezaImportMode
{
    /// <summary>Επεξεργάσιμο κείμενο, σπασμένο σε υποερωτήματα, με τις εικόνες του.</summary>
    Text,
    /// <summary>Η εκφώνηση ακριβώς όπως το PDF, ως εικόνα.</summary>
    PdfImage
}

public sealed class TrapezaImportResult
{
    public int ItemId { get; init; }
    public string IntroText { get; set; } = string.Empty;
    public List<ExamImageAsset> IntroImages { get; } = new();
    public List<ExamQuestion> Questions { get; } = new();
    public List<string> Notes { get; } = new();
    public decimal TotalPoints => Questions.Sum(q => q.Points);
}

/// <summary>
/// Μετατρέπει ένα θέμα της Τράπεζας σε υποερωτήματα του ExamBuilder.
/// Σε λειτουργία κειμένου τα υποερωτήματα εντοπίζονται από την αρίθμηση «2.1», «2.2»…
/// στην αρχή της παραγράφου και οι μονάδες από το «Μονάδες 9». Η ενδεικτική απάντηση
/// αντιστοιχίζεται με την ίδια αρίθμηση και μπαίνει στο κλειδί λύσεων.
/// </summary>
public sealed class TrapezaImportService(TrapezaService trapeza)
{
    private static readonly Regex SubItemRegex = new(@"^\s*(\d{1,2})\s*\.\s*(\d{1,2})\s*\.?(?=\s|$|[Α-Ωα-ωA-Za-z(«])\s*", RegexOptions.Compiled);
    private static readonly Regex HeadingRegex = new(@"^\s*(ΘΕΜΑ|Θ[εέ]μα)\s*\d+[οοº]?\s*[:.]?\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PointsRegex = new(@"μονάδ(?:ες|α)\s*[:\-]?\s*(\d+(?:[.,]\d+)?)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PointsOnlyRegex = new(@"^\s*\(?\s*μονάδ(?:ες|α)\s*[:\-]?\s*\d+(?:[.,]\d+)?\s*\)?\s*\.?\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public async Task<TrapezaImportResult> BuildAsync(TrapezaItem item, TrapezaImportMode mode, bool includeSolution)
    {
        var result = new TrapezaImportResult { ItemId = item.Id };
        var source = $"Τράπεζα Θεμάτων ΙΕΠ · κωδ. {item.Id}";

        byte[]? statementDoc = item.HasStatementDoc ? await trapeza.GetFileAsync(item.Id, TrapezaFileType.StatementDoc) : null;
        var statementBlocks = statementDoc is null ? null : SafeParse(statementDoc, result, "εκφώνησης");

        List<DocBlock>? solutionBlocks = null;
        if (includeSolution && item.HasSolutionDoc)
        {
            var solutionDoc = await trapeza.GetFileAsync(item.Id, TrapezaFileType.SolutionDoc);
            if (solutionDoc is not null) solutionBlocks = SafeParse(solutionDoc, result, "απάντησης");
        }
        var solution = solutionBlocks is null ? null : Split(solutionBlocks);

        if (mode == TrapezaImportMode.Text && statementBlocks is not null)
        {
            var statement = Split(statementBlocks);
            result.IntroText = BlocksToText(statement.Intro, out _);
            result.IntroImages.AddRange(ToImages(statement.Intro, ExamImageAlignment.Center));

            if (statement.Parts.Count == 0)
            {
                // Χωρίς αρίθμηση υποερωτημάτων: ένα υποερώτημα με όλο το κείμενο.
                var question = CreateQuestion(result.IntroText, ExtractPoints(statement.Intro), source);
                question.Images = new(result.IntroImages);
                result.IntroText = string.Empty;
                result.IntroImages.Clear();
                question.ModelAnswer = solution is null ? string.Empty : WholeText(solution);
                result.Questions.Add(question);
            }
            else
            {
                foreach (var part in statement.Parts)
                {
                    var text = BlocksToText(part.Blocks, out var points);
                    var question = CreateQuestion(text, points, source);
                    question.Images = new(ToImages(part.Blocks, ExamImageAlignment.Center));
                    question.ModelAnswer = FindAnswer(solution, part.Number, statement.Parts.IndexOf(part));
                    result.Questions.Add(question);
                }
            }

            return result;
        }

        // Λειτουργία εικόνας (ή δεν υπάρχει αρχείο Word): η εκφώνηση ως εικόνα από το PDF.
        if (mode == TrapezaImportMode.Text)
            result.Notes.Add("Δεν υπάρχει αρχείο Word για αυτό το θέμα· πέρασε ως εικόνα από το PDF.");

        if (!item.HasStatementPdf)
            throw new InvalidOperationException("Το θέμα δεν έχει αρχείο εκφώνησης.");

        var pdf = await trapeza.GetFileAsync(item.Id, TrapezaFileType.StatementPdf)
                  ?? throw new InvalidOperationException("Το PDF της εκφώνησης δεν βρέθηκε.");
        var pages = await TrapezaDocumentService.RenderPdfAsync(pdf);

        var totalPoints = statementBlocks is null ? 0m : ExtractPoints(statementBlocks);
        var imageQuestion = CreateQuestion("Να απαντήσετε στα ερωτήματα του θέματος.", totalPoints, source);
        imageQuestion.AnswerAreaType = AnswerAreaType.None;
        imageQuestion.AnswerLines = 0;
        imageQuestion.Images = new(pages.Select((page, index) =>
            ToAsset(page, $"trapeza_{item.Id}_σελ{index + 1}.png", ExamImageAlignment.Left)));
        imageQuestion.ModelAnswer = solution is null ? string.Empty : WholeText(solution);
        result.Questions.Add(imageQuestion);

        if (totalPoints == 0)
            result.Notes.Add("Οι μονάδες δεν βρέθηκαν αυτόματα· συμπλήρωσέ τες στο υποερώτημα.");

        return result;
    }

    // ------------------------------------------------------------------ διαχωρισμός

    private sealed record Part(string Number, List<DocBlock> Blocks);
    private sealed record SplitResult(List<DocBlock> Intro, List<Part> Parts);

    private static SplitResult Split(List<DocBlock> blocks)
    {
        var intro = new List<DocBlock>();
        var parts = new List<Part>();

        foreach (var block in blocks)
        {
            if (block is DocParagraph paragraph)
            {
                if (parts.Count == 0 && intro.Count == 0 && HeadingRegex.IsMatch(paragraph.Text))
                    continue; // «ΘΕΜΑ 2»: τον τίτλο τον δίνει το διαγώνισμα.

                var match = SubItemRegex.Match(paragraph.Text);
                if (match.Success && IsNextSubItem(parts, match))
                {
                    var rest = paragraph.Text[match.Length..];
                    var partBlocks = new List<DocBlock>();
                    if (!string.IsNullOrWhiteSpace(rest)) partBlocks.Add(new DocParagraph(rest));
                    parts.Add(new Part($"{match.Groups[1].Value}.{match.Groups[2].Value}", partBlocks));
                    continue;
                }
            }

            if (parts.Count == 0) intro.Add(block);
            else parts[^1].Blocks.Add(block);
        }

        return new SplitResult(intro, parts);
    }

    /// <summary>
    /// Δεκτό ως νέο υποερώτημα μόνο αν συνεχίζει την αρίθμηση (2.1 → 2.2 → 2.3), ώστε
    /// αριθμοί μέσα σε απαντήσεις (π.χ. «2.10», «3.51») να μη σπάνε λάθος το κείμενο.
    /// </summary>
    private static bool IsNextSubItem(List<Part> parts, Match match)
    {
        var major = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var minor = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (parts.Count == 0) return minor is >= 1 and <= 3;

        var last = parts[^1].Number.Split('.');
        return major == int.Parse(last[0], CultureInfo.InvariantCulture) &&
               minor == int.Parse(last[1], CultureInfo.InvariantCulture) + 1;
    }

    private static string FindAnswer(SplitResult? solution, string number, int index)
    {
        if (solution is null) return string.Empty;

        var part = solution.Parts.FirstOrDefault(p => p.Number == number)
                   ?? (index < solution.Parts.Count ? solution.Parts[index] : null);
        if (part is null) return string.Empty;

        var text = BlocksToText(part.Blocks, out _);
        var hasImages = part.Blocks.OfType<DocImage>().Any();
        if (hasImages)
            text = (text + "\n(Η απάντηση περιέχει και σχήμα/κώδικα: δες το PDF απάντησης της Τράπεζας.)").Trim();
        return text;
    }

    private static string WholeText(SplitResult split)
    {
        var builder = new StringBuilder(BlocksToText(split.Intro, out _));
        foreach (var part in split.Parts)
        {
            if (builder.Length > 0) builder.AppendLine();
            builder.Append(part.Number).Append(' ').Append(BlocksToText(part.Blocks, out _));
        }
        return builder.ToString().Trim();
    }

    // ------------------------------------------------------------------ κείμενο, μονάδες, εικόνες

    /// <summary>
    /// Κείμενο από παραγράφους και πίνακες. Οι σκέτες γραμμές «Μονάδες 9» αφαιρούνται
    /// και οι μονάδες αθροίζονται στο <paramref name="points"/>.
    /// </summary>
    private static string BlocksToText(IEnumerable<DocBlock> blocks, out decimal points)
    {
        points = 0m;
        var lines = new List<string>();

        foreach (var block in blocks)
        {
            switch (block)
            {
                case DocParagraph paragraph:
                    points += SumPoints(paragraph.Text);
                    if (!PointsOnlyRegex.IsMatch(paragraph.Text)) lines.Add(paragraph.Text.TrimEnd());
                    break;
                case DocTable table:
                    foreach (var row in table.Rows)
                    {
                        var cells = row.Select(cell => cell.Replace("\n", " · ").Trim()).Where(cell => cell.Length > 0);
                        var line = string.Join("   |   ", cells);
                        points += SumPoints(line);
                        if (line.Length > 0 && !PointsOnlyRegex.IsMatch(line)) lines.Add(line);
                    }
                    break;
            }
        }

        return string.Join("\n", lines).Trim();
    }

    private static decimal ExtractPoints(IEnumerable<DocBlock> blocks)
    {
        BlocksToText(blocks, out var points);
        return points;
    }

    private static decimal SumPoints(string text)
    {
        decimal sum = 0m;
        foreach (Match match in PointsRegex.Matches(text))
        {
            var value = match.Groups[1].Value.Replace(',', '.');
            if (decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) && number <= 100)
                sum += number;
        }
        return sum;
    }

    private static IEnumerable<ExamImageAsset> ToImages(IEnumerable<DocBlock> blocks, ExamImageAlignment alignment) =>
        blocks.OfType<DocImage>().Select((image, index) => ToAsset(image, $"trapeza_{index + 1}.png", alignment));

    private static ExamImageAsset ToAsset(DocImage image, string fileName, ExamImageAlignment alignment) => new()
    {
        FileName = fileName,
        MimeType = "image/png",
        DataBase64 = Convert.ToBase64String(image.Png),
        PixelWidth = image.PixelWidth,
        PixelHeight = image.PixelHeight,
        WidthCm = image.WidthCm,
        Placement = ExamImagePlacement.AfterText,
        Alignment = alignment,
        Layout = ExamImageLayout.Standalone,
        ShowInAnswerKey = true
    };

    private static ExamQuestion CreateQuestion(string text, decimal points, string source) => new()
    {
        Text = string.IsNullOrWhiteSpace(text) ? "Να απαντήσετε στο παρακάτω ερώτημα." : text,
        Points = points,
        Type = QuestionType.Development,
        AnswerAreaType = AnswerAreaType.Lines,
        AnswerLines = 6,
        Source = source
    };

    private static List<DocBlock>? SafeParse(byte[] docx, TrapezaImportResult result, string what)
    {
        try
        {
            return TrapezaDocumentService.ParseDocx(docx);
        }
        catch (Exception ex)
        {
            result.Notes.Add($"Το αρχείο Word της {what} δεν διαβάστηκε ({ex.Message}).");
            return null;
        }
    }
}
