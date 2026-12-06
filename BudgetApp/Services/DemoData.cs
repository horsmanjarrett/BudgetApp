using System.Text;
using BudgetApp.Data;
using Microsoft.EntityFrameworkCore;
using static BudgetApp.Services.Clock;

namespace BudgetApp.Services;

/// <summary>
/// Made-up data for the demo database, so the app can be shown without showing real numbers: a two-earner household
/// ("Sam" and "Alex") with RBC chequing and savings, a TFSA, an RRSP, a VISA and a mortgage paid weekly, over the last
/// 15 months. Amounts are typical Canadian household figures, randomized with a fixed seed so the demo looks the
/// same each time while its dates stay current.
/// </summary>
public static class DemoData
{
    /// <summary>Clears the demo database and fills it again, all or nothing.</summary>
    public static async Task ResetAsync(BudgetDb db)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        // Children first, so foreign keys don't get in the way.
        await db.Attachments.ExecuteDeleteAsync();
        await db.TransactionSplits.ExecuteDeleteAsync();
        await db.Transactions.ExecuteDeleteAsync();
        await db.Categories.ExecuteUpdateAsync(s => s.SetProperty(c => c.ReimburserId, (int?)null));
        await db.Reimbursers.ExecuteDeleteAsync();
        await db.RecurringItems.ExecuteDeleteAsync();
        await db.CategoryBudgets.ExecuteDeleteAsync();
        await db.SavingsGoals.ExecuteDeleteAsync();
        await db.ContributionRooms.ExecuteDeleteAsync();
        await db.ManualAssetValues.ExecuteDeleteAsync();
        await db.ManualAssets.ExecuteDeleteAsync();
        await db.Mortgages.ExecuteDeleteAsync();
        await db.StockTrades.ExecuteDeleteAsync();
        await db.SymbolPrices.ExecuteDeleteAsync();
        await db.Accounts.ExecuteDeleteAsync();
        await db.Settings.ExecuteDeleteAsync();
        await FillAsync(db);
        await tx.CommitAsync();
    }

    public static async Task FillAsync(BudgetDb db) => await new Builder(db).BuildAsync();

    sealed class Builder(BudgetDb db)
    {
        readonly Random _rng = new(20261016);
        readonly List<Transaction> _txns = [];
        Dictionary<string, int> _cat = [];
        Account _chq = null!, _sav = null!, _tfsa = null!, _rrsp = null!, _visa = null!;
        readonly DateOnly _today = Today, _start = MonthStart(Today).AddMonths(-14);

        public async Task BuildAsync()
        {
            _cat = await db.Categories.ToDictionaryAsync(c => c.Name, c => c.Id);
            await new People("Sam", "Alex").SaveAsync(db);

            _chq = Acct("Chequing ••1042", AccountRole.Chequing, Owner.Joint, "Transfers");
            _sav = Acct("Savings ••5518", AccountRole.Savings, Owner.Joint, "Savings");
            _tfsa = Acct("TFSA ••7731", AccountRole.Investment, Owner.PersonA, "TFSA");
            _rrsp = Acct("RRSP ••2290", AccountRole.Investment, Owner.PersonB, "RRSP");
            _visa = Acct("VISA ••4417", AccountRole.CreditCard, Owner.Joint, "Credit Card Payments");
            db.Accounts.AddRange(_chq, _sav, _tfsa, _rrsp, _visa);
            await db.SaveChangesAsync();

            var mortgage = Mortgage();
            var payday = Income();
            await new PaySchedule(PayFrequency.BiWeekly, payday, false).SaveAsync(db);
            Bills(mortgage);
            Savings();
            CardSpending();
            await WorkExpenses();
            CardPayments();
            Sweep();
            NeedsReview();

            db.Transactions.AddRange(_txns);
            await db.SaveChangesAsync();
            // Both sides of every demo transfer are there; this just pairs them, as an import would.
            await Transfers.PairAsync(db, _txns, await Categorizer.LoadAsync(db));
            AnchorBalances();
            Planning();
            Investments();
            await db.SaveChangesAsync();
            await Receipts();

            // Find the bills and paycheques, and confirm them so the forecast works straight away.
            await Recurring.RefreshAsync(db, _today);
            await db.RecurringItems.ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RecurringStatus.Confirmed).SetProperty(r => r.Reviewed, true));
            // The employer's paybacks go against Alex's work expenses.
            await Reimbursements.MatchPaymentsAsync(db);
        }

        const string Work = "Work expenses";

        /// <summary>
        /// Alex travels for work most months (hotel, fuel, meals on the VISA); Northshore pays it back on the 24th. This
        /// month's isn't paid yet, so the Reimbursements page and the dashboard show something owed.
        /// </summary>
        async Task WorkExpenses()
        {
            if (!_cat.ContainsKey(Work))
            {
                var c = new Category { Name = Work, Kind = CategoryKind.Expense, Color = "#14a3b8" };
                db.Categories.Add(c);
                await db.SaveChangesAsync();
                _cat[Work] = c.Id;
            }
            var payer = new Reimburser { Name = "Northshore Health (Alex's work)", MatchText = "NORTHSHORE HEALTH EXP", CategoryId = _cat[Work] };
            db.Reimbursers.Add(payer);
            await db.SaveChangesAsync();
            await db.Categories.Where(c => c.Id == _cat[Work]).ExecuteUpdateAsync(s => s.SetProperty(c => c.ReimburserId, payer.Id));

            foreach (var d in MonthDays(6).Where(d => d >= MonthStart(_today) || _rng.Next(4) > 0))
            {
                var nights = _rng.Next(1, 3);
                decimal[] costs = [-Between(139, 179) * nights, -Between(48, 75), -Between(22, 64) * nights];
                Add(_visa, d, "HOLIDAY INN EXPRESS SUDBURY", "", costs[0], Work, Owner.PersonB);
                Add(_visa, d.AddDays(1), "ESSO SUDBURY", "", costs[1], Work, Owner.PersonB);
                Add(_visa, d.AddDays(1), "BOSTON PIZZA SUDBURY", "", costs[2], Work, Owner.PersonB);
                Add(_chq, new DateOnly(d.Year, d.Month, 24), "Deposit", "NORTHSHORE HEALTH EXP CLAIM", -costs.Sum(), null, Owner.PersonB);
            }
        }

        Account Acct(string name, AccountRole role, Owner owner, string category) =>
            new() { Name = name, ImportName = name, Role = role, Owner = owner, CategoryId = _cat[category] };

        decimal Between(decimal lo, decimal hi) => Math.Round(lo + (decimal)_rng.NextDouble() * (hi - lo), 2);
        T Pick<T>(params T[] items) => items[_rng.Next(items.Length)];
        IEnumerable<DateOnly> Days() { for (var d = _start; d <= _today; d = d.AddDays(1)) yield return d; }
        IEnumerable<DateOnly> MonthDays(int day) =>
            Enumerable.Range(0, 15).Select(i => _start.AddMonths(i)).Select(m => new DateOnly(m.Year, m.Month, Math.Min(day, DateTime.DaysInMonth(m.Year, m.Month))))
                .Where(d => d >= _start && d <= _today);

        void Add(Account a, DateOnly date, string desc1, string desc2, decimal amount, string? category, Owner? owner = null)
        {
            if (date < _start || date > _today) return;
            _txns.Add(new Transaction
            {
                Date = date, Description = Merchant.Description(desc1, desc2), MerchantKey = Merchant.Key(desc1, desc2), Amount = amount,
                AccountId = a.Id, CategoryId = category is null ? null : _cat[category], CategorySource = CategorySource.Manual,
                ImportKey = $"demo-{_txns.Count:D5}", ImportedAt = DateTime.Now, Owner = owner,
            });
        }

        /// <summary>A transfer seen from both accounts, as it would be when both statements are imported.</summary>
        void Transfer(Account from, Account to, DateOnly date, decimal amount, string category)
        {
            var toDigits = AccountRoles.Digits(to.Name);
            var fromDigits = AccountRoles.Digits(from.Name);
            Add(from, date, "Online Banking transfer", $"WWW TRF DDA - {toDigits}", -amount, category);
            Add(to, date, "Online Banking transfer", $"WWW TRF DDA - {fromDigits}", amount, "Transfers");
        }

        Mortgage Mortgage()
        {
            var termStart = MonthStart(_today).AddMonths(-29);
            var first = termStart.AddDays(((int)DayOfWeek.Thursday - (int)termStart.DayOfWeek + 7) % 7 + 7);
            var m = new Mortgage
            {
                Name = "Mortgage", OriginalPrincipal = 420_000, AmortizationYears = 22, TermStartDate = termStart, BalanceAtTermStart = 386_000,
                RenewalDate = termStart.AddYears(5), AnnualRatePct = 4.89m, RateType = RateType.Fixed, Compounding = Compounding.SemiAnnual,
                Frequency = PaymentFrequency.Weekly, FirstPaymentDate = first, LumpSumLimitPct = 15, PaymentIncreaseLimitPct = 15,
            };
            m.PaymentAmount = MortgageMath.PaymentFor(m.BalanceAtTermStart, m.AnnualRatePct, m.Compounding, m.Frequency, m.AmortizationYears);
            db.Mortgages.Add(m);
            return m;
        }

        /// <summary>Adds the paycheques and other income; returns Sam's first payday, which sets the pay periods.</summary>
        DateOnly Income()
        {
            // Sam: every second Friday. Alex: the 15th and the last day of the month.
            var payday = _start.AddDays(((int)DayOfWeek.Friday - (int)_start.DayOfWeek + 7) % 7);
            for (var d = payday; d <= _today; d = d.AddDays(14))
                Add(_chq, d, "Payroll Deposit", "LAKEVIEW MANUFACTURING", 2_310 + (_rng.Next(5) == 0 ? Between(120, 340) : 0), "Paycheque", Owner.PersonA);
            foreach (var d in MonthDays(15).Concat(MonthDays(31)))
                Add(_chq, d, "Payroll Deposit", "NORTHSHORE HEALTH CENTRE", 1_640, "Paycheque", Owner.PersonB);
            foreach (var d in MonthDays(20)) Add(_chq, d, "Federal Payment", "CANADA CCB", 465.32m, "Other Income");
            foreach (var d in MonthDays(28).Where(d => d.Month == 4)) Add(_chq, d, "Federal Payment", "CANADA FED TAX REFUND", 1_236.40m, "Other Income");
            foreach (var d in MonthDays(30)) Add(_sav, d, "Interest", "INTEREST EARNED", Between(11, 24), "Other Income");
            return payday;
        }

        void Bills(Mortgage m)
        {
            for (var k = 0; ; k++)
            {
                var d = MortgageMath.PaymentDate(m.FirstPaymentDate, m.Frequency, k);
                if (d > _today) break;
                Add(_chq, d, "MORTGAGE PAYMENT", "RBC MTG", -m.PaymentAmount, "Mortgage");
            }
            foreach (var d in MonthDays(1))
            {
                Add(_chq, d, "Pre-authorized Debit", "CITY OF NORTHVIEW TAX", -318.00m, "Housing");
                var summer = d.Month is 7 or 8;
                Add(_chq, d, "Pre-authorized Debit", summer ? "CITY DAY CAMP" : "BRIGHT START DAYCARE", summer ? -880 : -620, "Childcare");
            }
            foreach (var d in MonthDays(5)) Add(_chq, d, "Insurance", "INTACT INSURANCE", -248.17m, "Insurance");
            foreach (var d in MonthDays(12)) Add(_chq, d, "Pre-authorized Debit", "ROGERS", d < _today.AddMonths(-5) ? -176.50m : -184.50m, "Phone & Internet");
            foreach (var d in MonthDays(18))
                Add(_chq, d, "Pre-authorized Debit", "PUC SERVICES HYDRO", -(d.Month is 6 or 7 or 8 or 12 or 1 or 2 ? Between(135, 175) : Between(88, 118)), "Utilities");
            foreach (var d in MonthDays(22))
                Add(_chq, d, "Pre-authorized Debit", "ENBRIDGE GAS", -(d.Month switch { 12 or 1 or 2 => Between(175, 225), 11 or 3 => Between(110, 150), 4 or 10 => Between(70, 95), _ => Between(38, 52) }), "Utilities");
            foreach (var d in MonthDays(17)) Add(_chq, d, "Pre-authorized Debit", "RELIANCE HOME COMFORT", -32.95m, "Utilities");
            foreach (var d in MonthDays(28)) Add(_chq, d, "Loan Payment", "TD AUTO FINANCE", -389.40m, "Gas & Transport");
            foreach (var d in MonthDays(27)) Add(_chq, d, "Service Fee", "MONTHLY FEE", -4.95m, "Fees & Interest");
            foreach (var d in MonthDays(9).Where((_, i) => i % 2 == 0)) Add(_chq, d, "ATM Withdrawal", "RBC ATM 0412", -Pick(60m, 80m, 100m), "Shopping");
            foreach (var d in MonthDays(3).Where(d => d.Month is 11 or 12)) Add(_chq, d, "Online Banking payment", "CANADAHELPS", -Pick(100m, 150m, 250m), "Donations");
            foreach (var d in MonthDays(10).Where(d => d.Month == 9)) Add(_chq, d, "Online Banking payment", "UNITED WAY", -200m, "Donations");
        }

        void Savings()
        {
            var payday = _start.AddDays(((int)DayOfWeek.Friday - (int)_start.DayOfWeek + 7) % 7);
            for (var d = payday; d <= _today; d = d.AddDays(14)) Transfer(_chq, _sav, d, 250, "Savings");
            foreach (var d in MonthDays(3)) Transfer(_chq, _tfsa, d, 300, "TFSA");
            foreach (var d in MonthDays(4)) Transfer(_chq, _rrsp, d, 200, "RRSP");
            foreach (var d in MonthDays(14).Where(d => d.Month == 2)) Transfer(_chq, _rrsp, d, 2_000, "RRSP");
            // A summer withdrawal from savings for the trip.
            foreach (var d in MonthDays(2).Where(d => d.Month == 7)) Transfer(_sav, _chq, d, 1_500, "Transfers");
        }

        void CardSpending()
        {
            foreach (var d in Days())
            {
                switch (d.DayOfWeek)
                {
                    case DayOfWeek.Saturday:
                        var costco = _rng.Next(3) == 0;
                        Add(_visa, d, costco ? "COSTCO WHOLESALE W512" : Pick("NO FRILLS #3021", "FOOD BASICS #644"), "", -(costco ? Between(210, 340) : Between(135, 245)), "Groceries");
                        break;
                    case DayOfWeek.Monday:
                        Add(_visa, d, Pick("PETRO-CANADA 1188", "ESSO CIRCLE K", "COSTCO GAS W512"), "", -Between(52, 86), "Gas & Transport");
                        break;
                    case DayOfWeek.Wednesday when _rng.Next(2) == 0:
                        Add(_visa, d, "METRO #187", "", -Between(18, 58), "Groceries");
                        break;
                }
                // Coffee and takeout a few times a week; a sit-down dinner now and then.
                if (_rng.Next(7) < 2) Add(_visa, d, "TIM HORTONS #2214", "", -Between(4.5m, 17), "Dining", Pick<Owner?>(Owner.PersonA, Owner.PersonB, null));
                if (_rng.Next(14) == 0) Add(_visa, d, Pick("PIZZA PIZZA #233", "A&W #4410", "SUBWAY 3381"), "", -Between(14, 46), "Dining");
                if (_rng.Next(30) == 0) Add(_visa, d, "MONTANA'S BBQ & BAR", "", -Between(68, 112), "Dining");
                // Shopping picks up in November and December.
                var holidays = d.Month is 11 or 12;
                if (_rng.Next(holidays ? 5 : 10) == 0)
                    Add(_visa, d, Pick("AMAZON.CA", "CANADIAN TIRE #214", "WALMART #3045", "WINNERS #412", "DOLLARAMA #918"), "", -Between(14, holidays ? 190 : 120), "Shopping",
                        _rng.Next(3) == 0 ? Owner.PersonB : null);
                if (_rng.Next(25) == 0) Add(_visa, d, Pick("THE CHILDREN'S PLACE", "TOYS R US #5512"), "", -Between(22, 85), "Kids");
                if (_rng.Next(18) == 0) Add(_visa, d, "SHOPPERS DRUG MART #1271", "", -Between(11, 62), "Health");
                if (_rng.Next(40) == 0) Add(_visa, d, "CINEPLEX #9031", "", -Between(38, 64), "Entertainment");
            }

            foreach (var d in MonthDays(2)) Add(_visa, d, "GOODLIFE FITNESS", "", -59.99m, "Subscriptions", Owner.PersonB);
            foreach (var d in MonthDays(9)) Add(_visa, d, "NETFLIX.COM", "", d < _today.AddMonths(-7) ? -18.99m : -20.99m, "Subscriptions");
            foreach (var d in MonthDays(14)) Add(_visa, d, "SPOTIFY P2C4", "", -11.99m, "Subscriptions", Owner.PersonA);
            foreach (var d in MonthDays(25)) Add(_visa, d, "APPLE.COM/BILL", "", -3.99m, "Subscriptions");
            foreach (var d in MonthDays(7).Where(d => d.Month == 9)) Add(_visa, d, "SOO MINOR HOCKEY ASSN", "", -465m, "Kids' Activities");
            foreach (var d in MonthDays(7).Where(d => d.Month is 4 or 10)) Add(_visa, d, "NORTHVIEW SWIM CLUB", "", -128m, "Kids' Activities");
            foreach (var d in MonthDays(16).Where(d => d.Month is 3 or 9)) Add(_visa, d, "SMILE DENTAL CLINIC", "", -Between(180, 265), "Health");
            foreach (var d in MonthDays(11).Where(d => d.Month is 5 or 11)) Add(_visa, d, "CANADIAN TIRE AUTO SERVICE", "", -Between(140, 480), "Gas & Transport");
            foreach (var d in MonthDays(8).Where(d => d.Month == 3)) Add(_visa, d, "WESTJET", "", -1_142.36m, "Travel");
            foreach (var d in MonthDays(12).Where(d => d.Month == 7)) Add(_visa, d, "HOLIDAY INN EXPRESS", "", -638.20m, "Travel");
            foreach (var d in MonthDays(19).Where(d => d.Month == 10)) Add(_visa, d, "AIRBNB", "", -384.00m, "Travel");
        }

        /// <summary>The card is paid in full from chequing on the 21st: everything charged since the last payment.</summary>
        void CardPayments()
        {
            var paidThrough = _start.AddDays(-1);
            foreach (var d in MonthDays(21))
            {
                var owed = -_txns.Where(t => t.AccountId == _visa.Id && t.CategoryId != _cat["Credit Card Payments"]
                                             && t.Date > paidThrough && t.Date <= d.AddDays(-1)).Sum(t => t.Amount);
                paidThrough = d.AddDays(-1);
                if (owed <= 0) continue;
                Add(_chq, d, "Online Banking payment - 4417", "RBC VISA", -owed, "Credit Card Payments");
                Add(_visa, d, "PAYMENT - THANK YOU / PAIEMENT - MERCI", "", owed, "Credit Card Payments");
            }
        }

        const decimal ChequingOpening = 2_500;

        /// <summary>
        /// Like most households, extra money doesn't pile up in chequing: on the 27th anything over about $3,500 is moved
        /// to savings, leaving roughly $2,800 for the month's bills.
        /// </summary>
        void Sweep()
        {
            var balance = ChequingOpening;
            var byDay = _txns.Where(t => t.AccountId == _chq.Id).GroupBy(t => t.Date).ToDictionary(g => g.Key, g => g.Sum(t => t.Amount));
            foreach (var d in Days())
            {
                balance += byDay.GetValueOrDefault(d);
                if (d.Day != 27 || balance <= 3_500) continue;
                var amount = Math.Floor((balance - 2_800) / 100) * 100;
                Transfer(_chq, _sav, d, amount, "Savings");
                balance -= amount;
            }
        }

        /// <summary>A few recent transactions that need a category check, so the review flow can be shown.</summary>
        void NeedsReview()
        {
            Add(_visa, _today.AddDays(-2), "SQ *FARMERS MARKET", "", -36.50m, null);
            Add(_visa, _today.AddDays(-4), "WALMART #3045", "", -84.17m, "Groceries");
            Add(_visa, _today.AddDays(-6), "PAYPAL *ETSY", "", -42.00m, null);
            foreach (var t in _txns.TakeLast(3))
            {
                t.NeedsReview = true;
                t.CategorySource = t.CategoryId is null ? CategorySource.None : CategorySource.History;
            }
        }

        /// <summary>Opening balances: chequing starts around $2,500 (more if it would ever dip under $900); savings and investments start with something in them.</summary>
        void AnchorBalances()
        {
            foreach (var (a, opening) in new[] { (_chq, ChequingOpening), (_sav, 6_200m), (_tfsa, 11_400m), (_rrsp, 23_800m), (_visa, 0m) })
            {
                var running = 0m;
                var low = 0m;
                foreach (var t in _txns.Where(t => t.AccountId == a.Id).OrderBy(t => t.Date)) { running += t.Amount; low = Math.Min(low, running); }
                var start = a == _chq ? Math.Max(opening, 900 - low) : opening;
                (a.KnownBalance, a.KnownBalanceDate) = (Math.Round(start + running, 2), _today);
            }
        }

        void Planning()
        {
            foreach (var (name, amount) in new[] { ("Groceries", 1_000m), ("Dining", 220m), ("Shopping", 350m), ("Gas & Transport", 700m), ("Entertainment", 80m), ("Kids", 120m), (Work, 600m) })
                db.CategoryBudgets.Add(new CategoryBudget { CategoryId = _cat[name], Amount = amount, Period = BudgetPeriod.Monthly, UpdatedAt = DateTime.Now });

            db.SavingsGoals.AddRange(
                new SavingsGoal { Name = "Emergency fund (6 months)", Target = 40_000, StartDate = _start, TargetDate = _today.AddMonths(14), Source = GoalSource.Account, AccountId = _sav.Id },
                new SavingsGoal { Name = "Next car", Target = 8_000, StartDate = _today.AddMonths(-6), TargetDate = _today.AddMonths(30), Source = GoalSource.Category, CategoryId = _cat["Savings"], ManualAmount = 1_200 },
                new SavingsGoal { Name = "Summer trip", Target = 3_500, StartDate = _today.AddMonths(-3), TargetDate = new DateOnly(_today.Year + 1, 6, 30), Source = GoalSource.Manual, ManualAmount = 1_150, Owner = Owner.PersonB });

            db.ContributionRooms.AddRange(
                new ContributionRoom { Kind = PlanKind.Tfsa, Owner = Owner.PersonA, Year = _today.Year, Room = 16_500 },
                new ContributionRoom { Kind = PlanKind.Rrsp, Owner = Owner.PersonB, Year = _today.Year, Room = 12_800, OtherContributions = 1_400 },
                new ContributionRoom { Kind = PlanKind.Tfsa, Owner = Owner.PersonA, Year = _today.Year - 1, Room = 13_200 });

            db.ManualAssets.AddRange(
                Asset("House", false, (_start, 455_000), (_today.AddMonths(-6), 472_000)),
                Asset("Car", false, (_start, 21_000), (_today.AddMonths(-3), 18_500)),
                Asset("Car loan", true, (_start, 14_200), (_today.AddMonths(-3), 10_100)));
        }

        ManualAsset Asset(string name, bool debt, params (DateOnly Date, decimal Value)[] values) => new()
        {
            Name = name, IsLiability = debt, Values = values.Select(v => new ManualAssetValue { Date = v.Date, Value = v.Value }).ToList(),
        };

        void Investments()
        {
            foreach (var (months, symbol, qty, price) in new[] { (13, "XEQT.TO", 30m, 28.40m), (10, "XEQT.TO", 25m, 29.85m), (6, "VFV.TO", 12m, 128.10m), (3, "XEQT.TO", 28m, 32.20m) })
                db.StockTrades.Add(new StockTrade { Symbol = symbol, TradeDate = _today.AddMonths(-months), Side = TradeSide.Buy, Quantity = qty, Price = price, Fees = 0, Currency = "CAD", Account = "TFSA" });
            db.SymbolPrices.AddRange(
                new SymbolPrice { Symbol = "XEQT.TO", Price = 34.12m, AsOf = _today, Currency = "CAD", Source = "Manual", UpdatedAt = DateTime.Now },
                new SymbolPrice { Symbol = "VFV.TO", Price = 141.25m, AsOf = _today, Currency = "CAD", Source = "Manual", UpdatedAt = DateTime.Now });
        }

        /// <summary>Simple drawn receipts on a few transactions, so the receipt features have something to show.</summary>
        async Task Receipts()
        {
            var picks = new[] { "COSTCO WHOLESALE", "SMILE DENTAL CLINIC", "CANADAHELPS" };
            foreach (var key in picks)
            {
                var word = key.Split(' ')[0];
                var t = await db.Transactions.Where(x => x.MerchantKey.StartsWith(word)).OrderByDescending(x => x.Date).FirstOrDefaultAsync();
                if (t is null) continue;
                var svg = $"""
                    <svg xmlns="http://www.w3.org/2000/svg" width="240" height="320" viewBox="0 0 240 320">
                      <rect width="240" height="320" fill="#fffef8" stroke="#ccc"/>
                      <text x="120" y="40" text-anchor="middle" font-family="monospace" font-size="16" font-weight="bold">{key}</text>
                      <text x="120" y="62" text-anchor="middle" font-family="monospace" font-size="11">{t.Date:yyyy-MM-dd}</text>
                      <line x1="20" y1="80" x2="220" y2="80" stroke="#999" stroke-dasharray="4 3"/>
                      <text x="20" y="110" font-family="monospace" font-size="12">ITEMS</text>
                      <text x="220" y="110" text-anchor="end" font-family="monospace" font-size="12">{-t.Amount:F2}</text>
                      <line x1="20" y1="260" x2="220" y2="260" stroke="#999" stroke-dasharray="4 3"/>
                      <text x="20" y="285" font-family="monospace" font-size="14" font-weight="bold">TOTAL</text>
                      <text x="220" y="285" text-anchor="end" font-family="monospace" font-size="14" font-weight="bold">${-t.Amount:F2}</text>
                      <text x="120" y="308" text-anchor="middle" font-family="monospace" font-size="9">DEMO RECEIPT</text>
                    </svg>
                    """;
                var data = Encoding.UTF8.GetBytes(svg);
                db.Attachments.Add(new Attachment
                {
                    TransactionId = t.Id, FileName = $"{key.ToLowerInvariant().Replace(' ', '-')}-receipt.svg", ContentType = "image/svg+xml",
                    Size = data.Length, Data = data, UploadedAt = DateTime.Now, Note = key == "SMILE DENTAL CLINIC" ? "For taxes (medical)" : null,
                });
            }
            await db.SaveChangesAsync();
        }
    }
}
