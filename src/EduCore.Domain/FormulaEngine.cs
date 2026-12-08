using System.Globalization;

namespace EduCore.Domain;

/// <summary>Evaluates a tenant grading formula version for components CC (attendance), GK (midterm), CK (final), each 0–10.</summary>
public static class FormulaEngine
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, FormulaExpression> Parsed = new();

    /// <summary>Expression formulas (P2) take precedence; older versions fall back to the three weights.</summary>
    public static decimal Evaluate(GradingFormula formula, decimal attendance, decimal midterm, decimal final)
    {
        if (string.IsNullOrWhiteSpace(formula.Expression)) return GradingCalculator.Calculate(formula, attendance, midterm, final);
        if (!GradingCalculator.ValidScores(attendance, midterm, final)) throw new ArgumentException("Invalid scores");
        var expression = Parsed.GetOrAdd(formula.Expression, FormulaExpression.Parse);
        return Math.Clamp(expression.Evaluate(attendance, midterm, final), 0m, 10m);
    }

    public static string Describe(GradingFormula f) => !string.IsNullOrWhiteSpace(f.Expression) ? f.Expression :
        string.Create(CultureInfo.InvariantCulture, $"{f.AttendanceWeight / 100m:0.##}*CC + {f.MidtermWeight / 100m:0.##}*GK + {f.FinalWeight / 100m:0.##}*CK");
}

/// <summary>Auto-grading of multiple-choice answers: an answer scores the question's points only when the selected set matches exactly.</summary>
public static class ExamGrader
{
    public static string Normalize(string? answer) =>
        string.Join(',', (answer ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal));

    public static (decimal Score, decimal Max) Grade(IReadOnlyDictionary<Guid, string> answers, IEnumerable<(Guid Id, string? Correct, decimal Points)> questions)
    {
        decimal score = 0, max = 0;
        foreach (var (id, correct, points) in questions)
        {
            if (string.IsNullOrWhiteSpace(correct)) continue;
            max += points;
            if (answers.TryGetValue(id, out var given) && Normalize(given) == Normalize(correct)) score += points;
        }
        return (score, max);
    }
}
