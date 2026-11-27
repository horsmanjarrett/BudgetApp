namespace BudgetApp.Tests;

public class MortgageTests
{
    // $500,000 at 5% fixed (compounded semi-annually, as Canadian law requires), 25-year amortization.
    [Theory]
    [InlineData(PaymentFrequency.Monthly, 2908.02)]
    [InlineData(PaymentFrequency.AcceleratedBiWeekly, 1454.01)]
    [InlineData(PaymentFrequency.BiWeekly, 1340.68)]
    public void Quotes_the_same_payment_as_a_lender(PaymentFrequency f, decimal expected) =>
        Assert.Equal(expected, MortgageMath.PaymentFor(500_000, 5, Compounding.SemiAnnual, f, 25));

    [Fact]
    public void Pays_off_on_schedule_and_sooner_with_a_lump_sum()
    {
        var m = new Mortgage
        {
            OriginalPrincipal = 500_000, BalanceAtTermStart = 500_000, AnnualRatePct = 5, Compounding = Compounding.SemiAnnual,
            Frequency = PaymentFrequency.Monthly, PaymentAmount = 2908.02m,
            TermStartDate = new DateOnly(2026, 1, 1), FirstPaymentDate = new DateOnly(2026, 2, 1), RenewalDate = new DateOnly(2031, 1, 1),
        };
        var plain = MortgageMath.Project(m);
        Assert.False(plain.NeverPaysOff);
        Assert.InRange(plain.Rows.Count, 299, 301);
        Assert.Equal(500_000m, plain.Rows.Sum(r => r.Principal), 0);

        var withLump = MortgageMath.Project(m, [new MortgageEvent(new DateOnly(2027, 1, 1), MortgageEventKind.LumpSum, 20_000)]);
        Assert.True(withLump.PayoffDate < plain.PayoffDate);
        Assert.True(withLump.Rows.Sum(r => r.Interest) < plain.Rows.Sum(r => r.Interest));
    }

    [Fact]
    public void Notices_when_payments_never_cover_the_interest()
    {
        var m = new Mortgage
        {
            BalanceAtTermStart = 500_000, AnnualRatePct = 8, Compounding = Compounding.SemiAnnual, Frequency = PaymentFrequency.Monthly,
            PaymentAmount = 1_000, TermStartDate = new DateOnly(2026, 1, 1), FirstPaymentDate = new DateOnly(2026, 2, 1),
        };
        Assert.True(MortgageMath.Project(m).NeverPaysOff);
    }
}

public class PasswordTests
{
    [Fact]
    public void Verifies_the_right_password_only()
    {
        var stored = PasswordHasher.Hash("correct horse battery");
        Assert.StartsWith("pbkdf2-sha512$", stored);
        Assert.Equal((true, false), PasswordHasher.Verify("correct horse battery", stored));
        Assert.False(PasswordHasher.Verify("correct horse batterY", stored).Ok);
        Assert.NotEqual(stored, PasswordHasher.Hash("correct horse battery")); // salted
    }

    [Fact]
    public void Garbage_never_matches() => Assert.Equal((false, false), PasswordHasher.Verify("anything", "not a hash"));

    [Theory]
    [InlineData("short")]
    [InlineData("aaaaaaaaaaaaaaaa")]
    [InlineData("jarrett-is-the-best")]
    [InlineData("password123456")]
    public void Refuses_weak_passwords(string password) => Assert.NotNull(PasswordHasher.Problem("jarrett", password));

    [Fact]
    public void Accepts_a_long_passphrase() => Assert.Null(PasswordHasher.Problem("jarrett", "maple canoe lantern drift"));
}
