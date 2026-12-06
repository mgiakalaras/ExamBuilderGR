using System.Globalization;

namespace ExamBuilderGR.Services;

/// <summary>
/// Ενιαία μορφοποίηση μονάδων (π.χ. 2,5) για UI, προεπισκόπηση και εκτύπωση.
/// </summary>
public static class PointsFormat
{
    public static readonly CultureInfo Greek = CultureInfo.GetCultureInfo("el-GR");

    public static string Format(decimal value) => value.ToString("0.##", Greek);

    public static readonly int[] Scales = [100, 20];
}
