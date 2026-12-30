using DesktopWidgets.Core.Search;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class ExpressionEvaluatorTests
{
    [Theory]
    [InlineData("2 + 3 * 4", "14")]
    [InlineData("(2 + 3) * 4", "20")]
    [InlineData("-5 + 3", "-2")]
    [InlineData("2 ^ 3 ^ 2", "512")]
    [InlineData("0.1 + 0.2", "0.3")]
    [InlineData("100 % 30", "10")]
    [InlineData("（１２＋８）×３÷５", "12")]
    [InlineData("(12＋8)×3÷5", "12")]
    [InlineData("sqrt(144)", "12")]
    [InlineData("abs(-7.5)", "7.5")]
    [InlineData("round(3.6)", "4")]
    [InlineData("floor(3.9)", "3")]
    [InlineData("ceil(3.1)", "4")]
    [InlineData("sin(0)", "0")]
    [InlineData("cos(0)", "1")]
    [InlineData("log10(1000)", "3")]
    [InlineData("ln(e)", "1")]
    public void TryEvaluate_ValidExpressions_ReturnsExpectedCleanResult(string expr, string expectedCopy)
    {
        Assert.True(ExpressionEvaluator.TryEvaluate(expr, out var result));
        Assert.Equal(expectedCopy, result.CopyText);
        Assert.False(string.IsNullOrWhiteSpace(result.FormattedDisplay));
    }

    [Fact]
    public void TryEvaluate_FormatsLargeNumbersWithSeparatorsAndRawCopyText()
    {
        Assert.True(ExpressionEvaluator.TryEvaluate("1024 * 1024", out var result));
        Assert.Equal("1048576", result.CopyText);
        Assert.Equal("1,048,576", result.FormattedDisplay);
    }

    [Fact]
    public void TryEvaluate_SupportsPiConstantCalculation()
    {
        Assert.True(ExpressionEvaluator.TryEvaluate("2 * pi", out var result));
        Assert.InRange(result.Value, 6.28318, 6.28319);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("2026")]
    [InlineData("360")]
    [InlineData("3.14159")]
    [InlineData("1 / 0")]
    [InlineData("sqrt(-1)")]
    [InlineData("hello + world")]
    [InlineData("1 +")]
    [InlineData("(1 + 2")]
    public void TryEvaluate_NonCalculationsOrInvalidExpressions_ReturnsFalse(string expr)
    {
        Assert.False(ExpressionEvaluator.TryEvaluate(expr, out _));
    }

    [Fact]
    public void TryEvaluate_RejectsExcessiveLengthAndDeepNesting()
    {
        var tooLong = string.Join("+", Enumerable.Repeat("1", 150));
        Assert.False(ExpressionEvaluator.TryEvaluate(tooLong, out _));

        var tooDeep = new string('(', 70) + "1+1" + new string(')', 70);
        Assert.False(ExpressionEvaluator.TryEvaluate(tooDeep, out _));
    }
}
