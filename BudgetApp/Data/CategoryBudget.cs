using System.ComponentModel.DataAnnotations;

namespace BudgetApp.Data;

public enum BudgetPeriod { Monthly, PayPeriod }

/// <summary>A spending limit for one Expense category, per calendar month or per pay period.</summary>
public class CategoryBudget
{
    public int Id { get; set; }
    public int CategoryId { get; set; }
    public Category Category { get; set; } = null!;
    public decimal Amount { get; set; }
    public BudgetPeriod Period { get; set; }
    /// <summary>"Close" once this percent of the budget is spent; null = the default (<see cref="Services.Budgets.DefaultCloseAt"/>).</summary>
    public int? CloseAtPercent { get; set; }
    /// <summary>"Over" once this percent is spent; null = the default (<see cref="Services.Budgets.DefaultOverAt"/>).</summary>
    public int? OverAtPercent { get; set; }
    public DateTime UpdatedAt { get; set; }
}
