namespace BudgetApp.Contracts;

/// <summary>Savings = money set aside (savings, TFSA, RRSP); counted as neither income nor spending, but tracked as saved.</summary>
public enum CategoryKind { Expense, Income, Transfer, Savings }

/// <summary>What an account is. Decides how money moved into it from chequing is counted, and which balances are charted.</summary>
public enum AccountRole { Chequing, Savings, Investment, CreditCard, Mortgage, Other, Cash }

/// <summary>Who an account or transaction belongs to. Names for A and B are set on the Settings page.</summary>
public enum Owner { Joint, PersonA, PersonB }

public enum BudgetStatus { OnTrack, Close, Over }

public enum GoalStatus { Done, OnTrack, Behind, NoDate }
