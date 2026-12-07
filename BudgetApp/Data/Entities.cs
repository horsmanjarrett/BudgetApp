using System.ComponentModel.DataAnnotations;

namespace BudgetApp.Data;

// CategoryKind, AccountRole and Owner are in BudgetShared (Enums.cs): the phone app uses them too.

/// <summary>How a transaction got its category. Manual means you set or confirmed it.</summary>
public enum CategorySource { None, Rule, History, Manual }

public enum TradeSide { Buy, Sell }

/// <summary>
/// What the app relies on a category for, so it keeps working if the category is renamed. At most one category per role;
/// set on the Categories page ("Used for").
/// </summary>
public enum CategoryRole { None, Paycheque, CardPayment, Mortgage, Utilities, Savings, Tfsa, Rrsp, Investments, Transfers }

/// <summary>Marks categories that matter at tax time; drives the year-end summary and TFSA/RRSP room.</summary>
public enum TaxTag { None, Rrsp, Tfsa, Donation, Medical, Childcare, KidsActivities, ProfessionalDues, OtherDeductible }

public class Account
{
    public int Id { get; set; }
    [MaxLength(100)] public string Name { get; set; } = "";
    /// <summary>The name bank files give this account (e.g. "Chequing ••1042"), so imports still find it after you rename it.</summary>
    [MaxLength(100)] public string? ImportName { get; set; }
    public AccountRole Role { get; set; }
    /// <summary>Category given to chequing transactions that move money into this account (e.g. TFSA, Credit Card Payments).</summary>
    public int? CategoryId { get; set; }
    /// <summary>Comma-separated words or digits that identify this account in other accounts' descriptions, e.g. "TFSA, 4521".</summary>
    [MaxLength(200)] public string? MatchText { get; set; }
    /// <summary>A balance you know (from a statement or OFX file) at the end of KnownBalanceDate; anchors the daily balance chart.</summary>
    public decimal? KnownBalance { get; set; }
    public DateOnly? KnownBalanceDate { get; set; }
    public Owner Owner { get; set; }
    /// <summary>Leave out of net worth, e.g. an investment account whose holdings are already on the Stocks page.</summary>
    public bool IncludeInNetWorth { get; set; } = true;
}

public class Category
{
    public int Id { get; set; }
    [MaxLength(100)] public string Name { get; set; } = "";
    public CategoryKind Kind { get; set; }
    public TaxTag TaxTag { get; set; }
    public CategoryRole Role { get; set; }
    /// <summary>Everything spent in this category is paid back by this business (unless a transaction says otherwise).</summary>
    public int? ReimburserId { get; set; }
    public Reimburser? Reimburser { get; set; }
    /// <summary>Colour used for this category in charts and labels, e.g. "#1baf7a".</summary>
    [MaxLength(9)] public string? Color { get; set; }
}

/// <summary>
/// Puts transactions whose description or merchant matches a pattern (see MatchPattern, e.g. "*horton*") in a category.
/// Normally a fallback for merchants with no history yet; an "always" rule wins over history.
/// </summary>
public class CategoryRule
{
    public int Id { get; set; }
    [MaxLength(100)] public string Pattern { get; set; } = "";
    /// <summary>Used before history (and before transfer matching), so every matching transaction gets this category.</summary>
    public bool Always { get; set; }
    public int CategoryId { get; set; }
    public Category Category { get; set; } = null!;
}

public class Transaction
{
    public int Id { get; set; }
    public DateOnly Date { get; set; }
    [MaxLength(400)] public string Description { get; set; } = "";
    /// <summary>Normalized merchant name used to learn categories from history, e.g. "WAL MART".</summary>
    [MaxLength(100)] public string MerchantKey { get; set; } = "";
    /// <summary>Negative = money out, positive = money in.</summary>
    public decimal Amount { get; set; }
    [MaxLength(3)] public string Currency { get; set; } = "CAD";
    public int AccountId { get; set; }
    public Account Account { get; set; } = null!;
    public int? CategoryId { get; set; }
    public Category? Category { get; set; }
    public CategorySource CategorySource { get; set; }
    public bool NeedsReview { get; set; }
    /// <summary>SHA-256 of the source row; prevents duplicates when statements overlap.</summary>
    [MaxLength(64)] public string ImportKey { get; set; } = "";
    public DateTime ImportedAt { get; set; }
    /// <summary>When present, the transaction's amount is divided across these categories and CategoryId is null.</summary>
    public List<TransactionSplit> Splits { get; set; } = [];
    /// <summary>Overrides the account's owner for this transaction (e.g. one person's purchase on the joint card).</summary>
    public Owner? Owner { get; set; }
    public List<Attachment> Attachments { get; set; } = [];
    /// <summary>
    /// On spending: to be paid back by this business (otherwise its category's, if any). On money in: a payment from it,
    /// filed against what it owes (see Reimbursements).
    /// </summary>
    public int? ReimburserId { get; set; }
    public Reimburser? Reimburser { get; set; }
    /// <summary>Not paid back, even though its category normally is (e.g. a personal purchase in "Work expenses").</summary>
    public bool NotReimbursed { get; set; }
    /// <summary>The other half of a transfer between two of your accounts: the money out of one and into the other (see Transfers).</summary>
    public int? TransferPairId { get; set; }
    /// <summary>
    /// Added by the app from the other account's side of a transfer, so this account's balance is right without
    /// downloading it. Replaced by the bank's own record when this account's statement is imported.
    /// </summary>
    public bool AddedFromTransfer { get; set; }
    /// <summary>
    /// Cash spending, kept on the Cash account: the cash expense and the "Cash" money in that matches it point at each
    /// other, so reports count the spending but the Cash account (and every bank balance) stays the same. See CashService.
    /// </summary>
    public int? CashPairId { get; set; }
    /// <summary>On a cash expense (and its match): the card or bank transaction it's the cash part of, e.g. $40 cash at the same shop.</summary>
    public int? CashForId { get; set; }
}

/// <summary>A business that pays you back for expenses, such as an employer or a client.</summary>
public class Reimburser
{
    public int Id { get; set; }
    [MaxLength(100)] public string Name { get; set; } = "";
    /// <summary>Text its payments contain on your statement, e.g. "ACME CORP EXP"; matching payments are filed automatically.</summary>
    [MaxLength(100)] public string MatchText { get; set; } = "";
    /// <summary>Where a payment goes when nothing is owed, or it pays more than is owed.</summary>
    public int? CategoryId { get; set; }
    public Category? Category { get; set; }
}

/// <summary>A receipt, warranty or tax slip attached to a transaction. Stored in the database so backups include it.</summary>
public class Attachment
{
    public int Id { get; set; }
    public int TransactionId { get; set; }
    public Transaction Transaction { get; set; } = null!;
    [MaxLength(260)] public string FileName { get; set; } = "";
    [MaxLength(100)] public string ContentType { get; set; } = "application/octet-stream";
    public long Size { get; set; }
    public byte[] Data { get; set; } = [];
    [MaxLength(200)] public string? Note { get; set; }
    /// <summary>E.g. when a warranty runs out; shown so you know when it's safe to throw the paper copy away.</summary>
    public DateOnly? KeepUntil { get; set; }
    public DateTime UploadedAt { get; set; }
}

/// <summary>Part of one transaction, e.g. a Walmart receipt that was partly Groceries and partly Kids.</summary>
public class TransactionSplit
{
    public int Id { get; set; }
    public int TransactionId { get; set; }
    public Transaction Transaction { get; set; } = null!;
    public int? CategoryId { get; set; }
    public Category? Category { get; set; }
    /// <summary>Same sign as the parent transaction; all splits add up to its amount.</summary>
    public decimal Amount { get; set; }
    [MaxLength(200)] public string? Note { get; set; }
}

public class StockTrade
{
    public int Id { get; set; }
    [MaxLength(20)] public string Symbol { get; set; } = "";
    public DateOnly TradeDate { get; set; }
    public TradeSide Side { get; set; }
    public decimal Quantity { get; set; }
    public decimal Price { get; set; }
    public decimal Fees { get; set; }
    [MaxLength(3)] public string Currency { get; set; } = "CAD";
    [MaxLength(50)] public string? Account { get; set; }
    [MaxLength(200)] public string? Notes { get; set; }
}

/// <summary>
/// The symbol for a security a broker's statement names only in words (e.g. "ROYAL BANK OF CANADA COMMON" → RY.TO),
/// remembered so the next statement imports without asking.
/// </summary>
public class SecurityAlias
{
    [Key, MaxLength(100)] public string Name { get; set; } = "";
    [MaxLength(20)] public string Symbol { get; set; } = "";
}

public class SymbolPrice
{
    [Key, MaxLength(20)] public string Symbol { get; set; } = "";
    public decimal Price { get; set; }
    public DateOnly AsOf { get; set; }
    [MaxLength(3)] public string? Currency { get; set; }
    /// <summary>"Yahoo" when fetched, "Manual" when typed in.</summary>
    [MaxLength(20)] public string Source { get; set; } = "Manual";
    public DateTime UpdatedAt { get; set; }
}

public enum PaymentFrequency { Monthly, SemiMonthly, BiWeekly, AcceleratedBiWeekly, Weekly, AcceleratedWeekly }

/// <summary>Canadian fixed-rate mortgages compound semi-annually; most variable-rate ones compound monthly.</summary>
public enum Compounding { SemiAnnual, Monthly }

public enum RateType { Fixed, Variable }

public class Mortgage
{
    public int Id { get; set; }
    [MaxLength(100)] public string Name { get; set; } = "Mortgage";
    /// <summary>Amount first borrowed; prepayment limits are usually a percentage of it.</summary>
    public decimal OriginalPrincipal { get; set; }
    public int AmortizationYears { get; set; } = 25;
    public DateOnly TermStartDate { get; set; }
    public decimal BalanceAtTermStart { get; set; }
    /// <summary>End of the current term, when the mortgage renews.</summary>
    public DateOnly RenewalDate { get; set; }
    public decimal AnnualRatePct { get; set; }
    public RateType RateType { get; set; }
    public Compounding Compounding { get; set; }
    public decimal PaymentAmount { get; set; }
    public PaymentFrequency Frequency { get; set; }
    /// <summary>First regular payment of this term; later payment dates step from it.</summary>
    public DateOnly FirstPaymentDate { get; set; }
    /// <summary>Balance from a statement, if you have one; more accurate than projecting from the term start.</summary>
    public decimal? KnownBalance { get; set; }
    public DateOnly? KnownBalanceDate { get; set; }
    public decimal LumpSumLimitPct { get; set; } = 10;
    public decimal PaymentIncreaseLimitPct { get; set; } = 10;

    /// <summary>A separate copy to edit, so the saved values stay put until you save.</summary>
    public Mortgage Copy() => (Mortgage)MemberwiseClone();
}

/// <summary>Simple key/value app settings, e.g. the pay schedule used for "per pay period" reports.</summary>
public class Setting
{
    [Key, MaxLength(50)] public string Key { get; set; } = "";
    [MaxLength(400)] public string Value { get; set; } = "";
}

public enum RecurrenceCadence { Weekly, BiWeekly, SemiMonthly, Monthly, Annual }

/// <summary>Suggested = found in your history, not yet reviewed. Only confirmed items feed the cash-flow forecast.</summary>
public enum RecurringStatus { Suggested, Confirmed, Dismissed }

/// <summary>A bill, paycheque or subscription that repeats on a regular schedule in one account, e.g. Rogers monthly from chequing.</summary>
public class RecurringItem
{
    public int Id { get; set; }
    public int AccountId { get; set; }
    public Account Account { get; set; } = null!;
    /// <summary>Same normalized merchant as Transaction.MerchantKey; with AccountId and MoneyIn identifies the series.</summary>
    [MaxLength(100)] public string MerchantKey { get; set; } = "";
    public bool MoneyIn { get; set; }
    [MaxLength(100)] public string Name { get; set; } = "";
    public int? CategoryId { get; set; }
    public Category? Category { get; set; }
    public RecurringStatus Status { get; set; }
    public RecurrenceCadence Cadence { get; set; }
    /// <summary>A date the item is due on; later due dates step from it by the cadence.</summary>
    public DateOnly AnchorDate { get; set; }
    /// <summary>For twice-a-month items, the other day of the month (31 = last day).</summary>
    public int? SecondDay { get; set; }
    /// <summary>Expected amount; negative = money out, positive = money in.</summary>
    public decimal Amount { get; set; }
    /// <summary>True when the amount changes every time (e.g. hydro), so a different charge isn't a price change.</summary>
    public bool Variable { get; set; }
    /// <summary>True once you've edited the amount or schedule; re-scanning history won't overwrite them.</summary>
    public bool UserEdited { get; set; }
    /// <summary>
    /// True once you've confirmed, dismissed, restored or edited it. Until then the scan makes its own guess: a regular schedule
    /// from the same business is confirmed for you (shown as "guessed"), so the forecast has a starting point.
    /// </summary>
    public bool Reviewed { get; set; }
    public DateOnly LastSeen { get; set; }
    public decimal LastAmount { get; set; }
    /// <summary>The charge before the last one, to spot price changes like $145 → $155.</summary>
    public decimal? PreviousAmount { get; set; }
    public int Occurrences { get; set; }
}

/// <summary>Where a goal's progress comes from.</summary>
public enum GoalSource
{
    /// <summary>You type the amount saved.</summary>
    Manual,
    /// <summary>The balance of one account (e.g. the savings account).</summary>
    Account,
    /// <summary>Money moved into a category since the goal started (e.g. everything categorized "Savings").</summary>
    Category,
}

public class SavingsGoal
{
    public int Id { get; set; }
    [MaxLength(100)] public string Name { get; set; } = "";
    public decimal Target { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly? TargetDate { get; set; }
    public GoalSource Source { get; set; }
    /// <summary>For an account goal: the first account; any others are in <see cref="MoreAccountIds"/>.</summary>
    public int? AccountId { get; set; }
    /// <summary>More accounts whose balances add up to an account goal, as "4,7" (e.g. savings and a TFSA).</summary>
    [MaxLength(200)] public string? MoreAccountIds { get; set; }
    public int? CategoryId { get; set; }
    /// <summary>Saved so far for a manual goal, or a starting amount added to category contributions.</summary>
    public decimal ManualAmount { get; set; }
    public Owner Owner { get; set; }
    public bool Archived { get; set; }

    /// <summary>Every account an account goal adds up.</summary>
    public List<int> AccountIds() =>
        [.. (AccountId is { } first ? [first] : Array.Empty<int>()),
         .. (MoreAccountIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => int.TryParse(x, out var id) ? id : 0).Where(id => id > 0 && id != AccountId)];

    public void SetAccountIds(IEnumerable<int> ids)
    {
        var list = ids.Distinct().ToList();
        AccountId = list.Count > 0 ? list[0] : null;
        MoreAccountIds = list.Count > 1 ? string.Join(",", list.Skip(1)) : null;
    }
}

public enum PlanKind { Tfsa, Rrsp }

/// <summary>Contribution room for one person's TFSA or RRSP in one year, from the CRA (My Account or Notice of Assessment).</summary>
public class ContributionRoom
{
    public int Id { get; set; }
    public PlanKind Kind { get; set; }
    public Owner Owner { get; set; }
    public int Year { get; set; }
    /// <summary>Room available at the start of the year (TFSA) or the RRSP deduction limit for that tax year.</summary>
    public decimal Room { get; set; }
    /// <summary>Contributions the bank statements don't show, e.g. payroll RRSP or a transfer from another bank.</summary>
    public decimal OtherContributions { get; set; }
    [MaxLength(200)] public string? Note { get; set; }
}

/// <summary>Something you own or owe that isn't an imported account: the house, a car, a line of credit, a car loan.</summary>
public class ManualAsset
{
    public int Id { get; set; }
    [MaxLength(100)] public string Name { get; set; } = "";
    public bool IsLiability { get; set; }
    public Owner Owner { get; set; }
    public bool Archived { get; set; }
    public List<ManualAssetValue> Values { get; set; } = [];
}

/// <summary>The value of a manual asset as of a date; net worth uses the latest value on or before each day.</summary>
public class ManualAssetValue
{
    public int Id { get; set; }
    public int ManualAssetId { get; set; }
    public ManualAsset Asset { get; set; } = null!;
    public DateOnly Date { get; set; }
    public decimal Value { get; set; }
}

/// <summary>Someone allowed to sign in from another device on the home network (this PC never needs to sign in).</summary>
public class AppUser
{
    public int Id { get; set; }
    [MaxLength(50)] public string UserName { get; set; } = "";
    /// <summary>Salted, slow hash of the password (see PasswordHasher); the password itself is never stored.</summary>
    [MaxLength(300)] public string PasswordHash { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? LastSignIn { get; set; }
    /// <summary>Wrong passwords in a row; the account locks for a while after too many.</summary>
    public int FailedSignIns { get; set; }
    public DateTime? LockedUntil { get; set; }
    /// <summary>Changes whenever the password does, which signs out every browser that signed in with the old one.</summary>
    [MaxLength(64)] public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>On Transactions, whether changing a category also changes that merchant's other transactions until you untick it.</summary>
    public bool CategoryAllFromMerchant { get; set; } = true;
    public List<ApiToken> Tokens { get; set; } = [];
}

/// <summary>A signed-in phone. Only a hash of the token is stored; revoking it signs that phone out.</summary>
public class ApiToken
{
    public int Id { get; set; }
    public int AppUserId { get; set; }
    public AppUser User { get; set; } = null!;
    [MaxLength(64)] public string TokenHash { get; set; } = "";
    [MaxLength(100)] public string DeviceName { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime LastUsed { get; set; }
    public DateTime ExpiresAt { get; set; }
}
