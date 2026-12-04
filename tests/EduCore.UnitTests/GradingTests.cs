using EduCore.Domain;

namespace EduCore.UnitTests;

public sealed class GradingTests
{
    [Fact]
    public void TenantFormulasProduceDifferentResultsWithoutCodeChanges()
    {
        var a = new GradingFormula { TenantId = Guid.NewGuid(), Version = 1,
            AttendanceWeight = 20, MidtermWeight = 30, FinalWeight = 50 };
        var b = new GradingFormula { TenantId = Guid.NewGuid(), Version = 1,
            AttendanceWeight = 10, MidtermWeight = 30, FinalWeight = 60 };
        Assert.Equal(8.2m, GradingCalculator.Calculate(a, 8, 7, 9));
        Assert.Equal(8.3m, GradingCalculator.Calculate(b, 8, 7, 9));
    }

    [Fact]
    public void InvalidWeightsAndScoresAreRejected()
    {
        Assert.False(GradingCalculator.ValidWeights(20, 30, 49));
        Assert.False(GradingCalculator.ValidWeights(-1, 31, 70));
        Assert.False(GradingCalculator.ValidScores(8, 7, 11));
        var invalid = new GradingFormula { TenantId = Guid.NewGuid(), Version = 1,
            AttendanceWeight = 20, MidtermWeight = 30, FinalWeight = 49 };
        Assert.Throws<ArgumentException>(() => GradingCalculator.Calculate(invalid, 8, 7, 9));
    }
}
