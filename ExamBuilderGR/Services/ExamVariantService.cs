using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExamBuilderGR.Models;

namespace ExamBuilderGR.Services;

/// <summary>
/// Δημιουργεί τις ομάδες Α/Β/Γ/Δ ενός διαγωνίσματος.
/// Η Ομάδα Α είναι το διαγώνισμα όπως γράφτηκε. Στις υπόλοιπες ανακατεύονται, με σταθερό
/// (ντετερμινιστικό) τρόπο, οι προτάσεις Σ/Λ, οι επιλογές πολλαπλής, οι στήλες αντιστοίχισης
/// και οι προτάσεις συμπλήρωσης κενού. Η σειρά των θεμάτων και των υποερωτημάτων δεν αλλάζει.
/// Το κλειδί λύσεων κάθε ομάδας προκύπτει από το ίδιο ανακατεμένο αντίγραφο, άρα είναι πάντα σωστό.
/// </summary>
public static class ExamVariantService
{
    private static readonly string[] Labels = ["Α", "Β", "Γ", "Δ"];

    private static readonly JsonSerializerOptions CloneOptions = CreateOptions();

    public static string GetGroupLabel(int groupIndex) =>
        groupIndex >= 0 && groupIndex < Labels.Length ? Labels[groupIndex] : (groupIndex + 1).ToString();

    public static IReadOnlyList<string> GetGroupNames(int groupCount) =>
        Enumerable.Range(0, Math.Clamp(groupCount, 1, Labels.Length))
            .Select(index => $"Ομάδα {GetGroupLabel(index)}")
            .ToList();

    /// <summary>
    /// Επιστρέφει το διαγώνισμα που θα εκτυπωθεί για την ομάδα. Για την Ομάδα Α (ή όταν
    /// δεν υπάρχουν ομάδες) επιστρέφεται το ίδιο αντικείμενο χωρίς αντιγραφή.
    /// </summary>
    public static ExamDocument CreateVariant(ExamDocument exam, int groupIndex)
    {
        if (exam.GroupCount <= 1 || groupIndex <= 0) return exam;

        var json = JsonSerializer.Serialize(exam, CloneOptions);
        var variant = JsonSerializer.Deserialize<ExamDocument>(json, CloneOptions)
                      ?? throw new InvalidOperationException("Η ομάδα δεν δημιουργήθηκε.");

        var baseSeed = StableSeed(exam.Id) ^ (groupIndex * 7919);
        var questionIndex = 0;

        foreach (var section in variant.Sections)
        {
            foreach (var question in section.Questions)
            {
                question.NormalizeLegacyStructures();
                var seed = unchecked(baseSeed * 31 + questionIndex * 104729);
                questionIndex++;

                switch (question.Type)
                {
                    case QuestionType.TrueFalse:
                        question.TrueFalseItems = new ObservableCollection<TrueFalseItem>(
                            Shuffle(question.TrueFalseItems, seed));
                        break;
                    case QuestionType.MultipleChoice:
                        question.MultipleChoiceOptions = new ObservableCollection<MultipleChoiceOption>(
                            Shuffle(question.MultipleChoiceOptions, seed));
                        break;
                    case QuestionType.FillBlank:
                        question.FillBlankSentences = new ObservableCollection<FillBlankSentence>(
                            Shuffle(question.FillBlankSentences, seed));
                        break;
                    case QuestionType.Matching:
                        var newSeed = Math.Abs(unchecked(question.MatchingShuffleSeed + seed)) % int.MaxValue;
                        question.MatchingShuffleSeed = newSeed == 0 ? 1 : newSeed;
                        break;
                }
            }
        }

        return variant;
    }

    private static List<T> Shuffle<T>(IEnumerable<T> source, int seed)
    {
        var original = source.ToList();
        var list = original.ToList();
        var random = new Random(seed);
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        // Η ομάδα δεν πρέπει να είναι ίδια με την Α όταν υπάρχουν τουλάχιστον δύο στοιχεία.
        if (list.Count > 1 && list.SequenceEqual(original))
            list = list.Skip(1).Concat(list.Take(1)).ToList();

        return list;
    }

    private static int StableSeed(Guid id)
    {
        var bytes = id.ToByteArray();
        var hash = 17;
        foreach (var b in bytes) hash = unchecked(hash * 31 + b);
        return hash;
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
