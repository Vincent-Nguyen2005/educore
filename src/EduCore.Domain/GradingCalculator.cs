namespace EduCore.Domain;

public static class GradingCalculator
{
    public static bool ValidWeights(decimal attendance, decimal midterm, decimal final) =>
        attendance is >= 0 and <= 100 && midterm is >= 0 and <= 100 && final is >= 0 and <= 100 &&
        attendance + midterm + final == 100;

    public static bool ValidScores(decimal attendance, decimal midterm, decimal final) =>
        attendance is >= 0 and <= 10 && midterm is >= 0 and <= 10 && final is >= 0 and <= 10;

    public static decimal Calculate(GradingFormula formula, decimal attendance, decimal midterm, decimal final)
    {
        if (!ValidWeights(formula.AttendanceWeight, formula.MidtermWeight, formula.FinalWeight) ||
            !ValidScores(attendance, midterm, final)) throw new ArgumentException("Invalid weights or scores");
        return Math.Round((attendance * formula.AttendanceWeight + midterm * formula.MidtermWeight +
            final * formula.FinalWeight) / 100m, 2, MidpointRounding.AwayFromZero);
    }
}
