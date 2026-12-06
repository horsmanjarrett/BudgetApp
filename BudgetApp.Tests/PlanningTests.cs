using static BudgetApp.Services.Clock;

namespace BudgetApp.Tests;

public class PlanningTests
{
    static readonly Account Chequing = new() { Id = 1, Name = "Chequing", Role = AccountRole.Chequing, Owner = Owner.PersonA };
    static readonly Account Tfsa = new() { Id = 2, Name = "TFSA", Role = AccountRole.Savings, Owner = Owner.PersonA };
    static readonly Dictionary<int, Account> Accounts = new() { [1] = Chequing, [2] = Tfsa };

    static TxRow Row(DateOnly date, decimal amount, int accountId = 1, int? categoryId = 9, TaxTag tag = TaxTag.None, Owner owner = Owner.PersonA) =>
        new(0, date, "transfer", accountId, accountId == 1 ? "Chequing" : "TFSA", amount, categoryId, "TFSA", CategoryKind.Savings, "TRANSFER", owner, tag);

    [Fact]
    public void Contribution_windows_follow_the_cra_rules()
    {
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), Planning.Window(PlanKind.Tfsa, 2026));
        Assert.Equal((new DateOnly(2026, 3, 2), new DateOnly(2027, 3, 1)), Planning.Window(PlanKind.Rrsp, 2026));
    }

    [Theory]
    [InlineData(2008, 0)]
    [InlineData(2015, 10000)]
    [InlineData(2023, 6500)]
    [InlineData(2026, 7000)]
    public void Knows_each_years_tfsa_limit(int year, decimal limit) => Assert.Equal(limit, Planning.TfsaLimit(year));

    [Fact]
    public void Tfsa_status_counts_this_persons_deposits_from_everyday_accounts()
    {
        var room = new ContributionRoom { Kind = PlanKind.Tfsa, Owner = Owner.PersonA, Year = 2026, Room = 7000, OtherContributions = 250 };
        TxRow[] rows =
        [
            Row(new(2026, 2, 1), -3000, tag: TaxTag.Tfsa),
            Row(new(2026, 5, 1), 500, tag: TaxTag.Tfsa),                         // a withdrawal back to chequing
            Row(new(2026, 2, 1), 3000, accountId: 2, tag: TaxTag.Tfsa),          // the same deposit seen from the TFSA side
            Row(new(2026, 3, 1), -2000, tag: TaxTag.Tfsa, owner: Owner.PersonB), // someone else's TFSA
            Row(new(2025, 12, 30), -1000, tag: TaxTag.Tfsa),                     // last year
        ];

        var s = Planning.Status(room, rows, Accounts);

        Assert.Equal((3000m, 500m, 3250m, 3750m), (s.Imported, s.Withdrawals, s.Contributed, s.Left));
        Assert.Equal(3750m + 500m + 7000m, Planning.NextTfsaRoom(s));
    }

    [Theory]
    [InlineData(6500, false)]   // within the $2,000 RRSP over-contribution buffer
    [InlineData(7500, true)]
    public void Rrsp_is_over_only_past_the_buffer(decimal imported, bool over)
    {
        var room = new ContributionRoom { Kind = PlanKind.Rrsp, Year = 2026, Room = 5000 };
        Assert.Equal(over, new RoomStatus(room, imported, 0, default, default).Over);
    }

    [Fact]
    public void A_category_goal_projects_from_the_last_three_months_pace()
    {
        var goal = new SavingsGoal { Name = "Trip", Target = 600, Source = GoalSource.Category, CategoryId = 9, StartDate = Today.AddDays(-200), TargetDate = Today.AddDays(120) };
        TxRow[] rows = [Row(Today.AddDays(-30), -300)];

        var p = Planning.Progress(goal, rows, Accounts);

        Assert.Equal((300m, 101.47m, GoalStatus.OnTrack), (p.Saved, p.PerMonthLately, p.Status));
        Assert.Equal(0.5, p.Fraction);
        Assert.True(p.ProjectedDate <= goal.TargetDate);
    }

    [Theory]
    [InlineData(1000, true, GoalStatus.Done)]
    [InlineData(200, true, GoalStatus.Behind)]    // nothing saved lately, so no projected date
    [InlineData(200, false, GoalStatus.NoDate)]
    public void Manual_goals_report_their_status(decimal saved, bool hasDate, GoalStatus status)
    {
        var goal = new SavingsGoal { Target = 1000, ManualAmount = saved, StartDate = Today.AddDays(-10), TargetDate = hasDate ? Today.AddMonths(4) : null };
        var p = Planning.Progress(goal, [], Accounts);
        Assert.Equal(status, p.Status);
        Assert.Equal(1000 - saved, p.Remaining);
    }

    [Fact]
    public void An_account_goal_adds_up_every_account_picked()
    {
        var goal = new SavingsGoal { Target = 10_000, Source = GoalSource.Account, StartDate = Today.AddDays(-100) };
        goal.SetAccountIds([2, 1, 2]);
        Assert.Equal((2, "1"), (goal.AccountId!.Value, goal.MoreAccountIds));
        Assert.Equal([2, 1], goal.AccountIds());
        TxRow[] rows = [Row(Today.AddDays(-10), 1500, accountId: 1), Row(Today.AddDays(-10), 2500, accountId: 2)];

        var p = Planning.Progress(goal, rows, Accounts);

        Assert.Equal(4000m, p.Saved);
    }
}
