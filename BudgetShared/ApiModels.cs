namespace BudgetApp.Contracts;

// What the phone app sends to and gets back from the PC app's /api. Enums travel as text, e.g. "Expense".

public record LoginRequest(string UserName, string Password, string? DeviceName);
public record LoginResponse(string Token, DateTime ExpiresAt, string UserName);
public record MeResponse(string UserName, string PersonA, string PersonB, DateOnly Today);

public record CategoryDto(int Id, string Name, CategoryKind Kind);
public record AccountDto(int Id, string Name, AccountRole Role, Owner Owner, decimal? Balance);

public record TxDto(int Id, DateOnly Date, string Description, string Merchant, int AccountId, string Account, decimal Amount,
    int? CategoryId, string? Category, bool NeedsReview, bool IsSplit, Owner Owner, int Receipts);
public record TxPage(int Total, int Page, int PageSize, decimal Net, IReadOnlyList<TxDto> Items);
public record SetCategoryRequest(int? CategoryId);
/// <summary>A category is set on every transaction from the same merchant; AlsoUpdated counts the others that changed.</summary>
public record SetCategoryResponse(string Merchant, int AlsoUpdated);

public record ReceiptDto(int Id, int TransactionId, string FileName, string ContentType, long Size, string? Note, DateOnly? KeepUntil, DateTime UploadedAt)
{
    public string Url => $"api/receipts/{Id}";
}

/// <summary>A spending group in a highest-to-lowest list (a category id or a merchant name as the key).</summary>
public record Ranked(string Key, string Name, decimal Amount);

public record BudgetDto(int CategoryId, string Name, string Per, DateOnly PeriodStart, DateOnly PeriodEnd, decimal Budget, decimal Spent,
    decimal Projected, decimal Remaining, BudgetStatus Status);
public record PaydayLowDto(DateOnly Payday, decimal TodayBalance, decimal LowCertain, DateOnly LowCertainDate, decimal LowTypical, DateOnly LowTypicalDate);
/// <summary>The month so far. In = Out + ToSavings + unspent; Out includes card purchases when made.</summary>
public record DashboardDto(string Month, decimal In, decimal Out, decimal Net, decimal ToSavings, int NeedsReview, PaydayLowDto? LowBeforePayday,
    IReadOnlyList<BudgetDto> BudgetsToWatch, IReadOnlyList<Ranked> TopSpending);
public record MonthDto(string Month, decimal In, decimal Out, decimal Net);
/// <summary>Saved here is income minus spending (left over); ToSavings is what was moved into savings, TFSA and RRSP.</summary>
public record SummaryDto(DateOnly From, DateOnly To, decimal In, decimal Out, decimal Saved, decimal ToSavings,
    IReadOnlyList<Ranked> Spending, IReadOnlyList<MonthDto> Months);

public record BillDto(int Id, string Name, DateOnly Due, decimal Amount, string Account, bool Missed);
public record GoalDto(int Id, string Name, decimal Target, decimal Saved, DateOnly? TargetDate, decimal? NeededPerMonth, GoalStatus Status);
public record WorthItemDto(string Name, string Group, bool IsLiability, decimal Value);
public record NetWorthDto(decimal Assets, decimal Liabilities, decimal Net, IReadOnlyList<WorthItemDto> Items);
public record PaymentDto(DateOnly Date, decimal Payment, decimal Interest, decimal Principal, decimal BalanceAfter);
public record MortgageDto(string Name, decimal RatePct, decimal BalanceToday, PaymentDto? NextPayment, DateOnly RenewalDate,
    decimal BalanceAtRenewal, DateOnly? PayoffDate, decimal InterestLeft);
