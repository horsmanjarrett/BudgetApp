using BudgetApp.Components.Shared;

namespace BudgetApp.Tests;

/// <summary>Typed amounts (split parts, budgets) read the same on every computer, whatever its region setting.</summary>
public class AmountBoxTests
{
    [Theory]
    [InlineData("12.", 12)]
    [InlineData("12.5", 12.5)]
    [InlineData(" $1,250.55 ", 1250.55)]
    [InlineData(".5", 0.5)]
    public void Amounts_parse_with_a_decimal_point(string text, decimal expected)
    {
        Assert.True(AmountBox.Parse(text, out var amount));
        Assert.Equal(expected, amount);
    }

    [Fact]
    public void Blank_is_no_amount_and_words_are_not_an_amount()
    {
        Assert.True(AmountBox.Parse("  ", out var blank));
        Assert.Null(blank);
        Assert.False(AmountBox.Parse("12,5x", out _));
    }
}
