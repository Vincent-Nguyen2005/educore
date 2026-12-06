using EduCore.Domain;

namespace EduCore.UnitTests;

public sealed class FormulaExpressionTests
{
    [Theory]
    [InlineData("0.2*CC + 0.3*GK + 0.5*CK", 8.2)]
    [InlineData("CK < 3 ? 0 : 0.1*CC + 0.3*GK + 0.6*CK", 8.3)]
    [InlineData("round(max(0.4*GK + 0.6*CK, CK), 1)", 9)]
    [InlineData("min(10, (cc + gk + ck) / 3)", 8)]
    [InlineData("-(-CK)", 9)]
    public void EvaluatesWhitelistedExpressions(string source, double expected) =>
        Assert.Equal((decimal)expected, FormulaExpression.Parse(source).Evaluate(8, 7, 9));

    [Fact]
    public void ConditionalUsesTheFinalExamThreshold()
    {
        var f = FormulaExpression.Parse("CK < 3 ? 0 : 0.1*CC + 0.3*GK + 0.6*CK");
        Assert.Equal(0m, f.Evaluate(10, 10, 2.5m));
    }

    [Theory]
    [InlineData("0.2*CC + 0.3*GK + 0.5*DIEM")]          // undeclared variable
    [InlineData("System.IO.File.Delete(\"x\")")]         // code injection attempt
    [InlineData("exp(CK)")]                              // function not on the whitelist
    [InlineData("CC; GK")]                               // illegal character
    [InlineData("(CC + GK")]                             // unbalanced parenthesis
    [InlineData("CC / (GK - GK)")]                       // division by zero on samples
    [InlineData("CC * 2")]                               // result above 10
    [InlineData("")]
    public void RejectsUnsafeOrInvalidExpressions(string source) => Assert.False(FormulaExpression.Validate(source).Ok);

    [Fact]
    public void EngineUsesExpressionWhenPresentAndWeightsOtherwise()
    {
        var weights = new GradingFormula { Version = 1, AttendanceWeight = 20, MidtermWeight = 30, FinalWeight = 50 };
        var expression = new GradingFormula { Version = 2, Expression = "CK < 3 ? 0 : 0.1*CC + 0.3*GK + 0.6*CK" };
        Assert.Equal(8.2m, FormulaEngine.Evaluate(weights, 8, 7, 9));
        Assert.Equal(8.3m, FormulaEngine.Evaluate(expression, 8, 7, 9));
    }

    [Fact]
    public void GraderRequiresTheExactAnswerSet()
    {
        var q1 = Guid.NewGuid(); var q2 = Guid.NewGuid();
        var (score, max) = ExamGrader.Grade(new Dictionary<Guid, string> { [q1] = "b", [q2] = "C, A" },
            [(q1, "B", 1m), (q2, "A,C", 2m)]);
        Assert.Equal((3m, 3m), (score, max));
        Assert.Equal((1m, 3m), ExamGrader.Grade(new Dictionary<Guid, string> { [q1] = "B", [q2] = "A" }, [(q1, "B", 1m), (q2, "A,C", 2m)]));
    }
}
