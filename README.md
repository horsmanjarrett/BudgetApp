# BudgetApp

Personal budget and stock tracker. Blazor Server (.NET 9) + SQLite. Runs locally; no bank credentials are used or stored. No database server, Visual Studio or .NET install is needed to run the published app.

## Run

Open `BudgetApp.sln` in Visual Studio, or from this folder:

```
dotnet run --project BudgetApp --launch-profile http
```

Then open http://localhost:5193. On first start the app creates its database files (`Budget.db`, `Budget_Demo.db`) and seeds default categories and keyword rules. They live in `%LOCALAPPDATA%\BudgetApp` on Windows and `~/Library/Application Support/BudgetApp` on a Mac; set `DataFolder` in `appsettings.json` (or start with `--DataFolder "path"`) to keep them elsewhere.

## Giving it to someone (USB stick)

**Without building anything:** every push to `master` makes GitHub build the apps (`.github/workflows/publish.yml`), test them and put them on the repo's **Releases** page as **Latest build**. Download the file for the computer from there; nothing needs to be installed. To rebuild without pushing, go to **Actions → Build the app → Run workflow**.

**Building on this PC** (needs the .NET 9 SDK):

```
.\BudgetApp\publish.ps1
```

Builds `BudgetApp\dist\BudgetApp-Windows.exe`, `dist/BudgetApp-Mac-AppleSilicon` and `dist/BudgetApp-Mac-Intel`: each is one self-contained file (.NET, the web pages and SQLite inside), plus `README-USB.txt` with instructions for the person running it. Double-clicking starts the app and opens the browser; closing the window stops it. `.\publish.ps1 -Only win-x64` builds just one.

## Projects

| Folder | What it is |
|---|---|
| `BudgetApp` | The PC app |
| `BudgetPhone` | The Android app (`build-android.ps1` builds it and puts it on the Settings page for download). Not in `BudgetApp.sln`, since it needs the .NET MAUI workload; open `BudgetPhone\BudgetPhone.csproj` on its own |
| `BudgetShared` | What the PC app's `/api` and the phone app exchange, shared so the two can't drift apart |
| `BudgetApp.Tests` | Unit tests for the money maths, plus Moq tests for the services: run `dotnet test` here or in that folder. Services that use the database get a mocked `IDbContextFactory` serving an in-memory SQLite copy of the schema (`TestDb`), and stock prices use a mocked web handler, so tests never touch your data or the internet |

Builds don't leave background build processes running (`Directory.Build.rsp` / `Directory.Build.props` in each folder).

## Getting data in

In RBC Online Banking, use **Download Transactions** and choose CSV or Quicken/Money (.qfx/.ofx), then upload on the **Import** page. Overlapping date ranges are de-duplicated. Only the last 4 digits of account numbers are stored.

VISA **statements** work too: open the card's Statements in Online Banking, save each as a PDF, and upload it the same way. The importer reads the statement period, the card's last 4 digits, every transaction (both the "JUN 10 JUN 11" and older "10-Jul" layouts), and the new balance, which becomes the card's known balance. Purchases come in as money out and payments/refunds as money in, matching the CSV. The same purchase from a statement and a CSV for the same days is only counted once (matched on card, date, amount and merchant). Scanned or photographed statements (images) aren't supported; use the PDF.

## Auto-categorizing

Each description is reduced to a merchant key (`WAL-MART #3045 SAULT STE MARIE ON` → `WAL MART`). New transactions take the category you've most often used for that merchant; your confirmed choices weigh 3× more than automatic guesses. If a merchant is split across categories (Walmart → Groceries / Kids), the transaction is flagged **needs review**. Keyword rules are only a fallback for merchants with no history.

On **Transactions**, changing a category confirms it. With the **all** box beside the category ticked, every other transaction from that merchant changes too (with **Undo the others**); untick it for a one-off. Whether it starts ticked is set under **Settings → Your account**. The filters stay at the top of the window while you scroll.

## Category colours

Each category has a colour, used wherever it appears: budgets, the dashboard's spending chart, the "Where the money goes" bars, report tables and transaction rows. Common categories start with sensible defaults; click the colour dot on **Categories** to pick another from 12 easy-to-tell-apart colours, or **Any colour…** for any shade.

## What categories are used for

Some categories matter to the app's own logic: paycheques set the pay schedule, mortgage and card payments are left out of "biggest one-off expense", utilities are bills whose amount varies, and money moved into savings, TFSA, RRSP or another account goes to its matching category. The **Used for** column on **Categories** says which category plays each part, so you can rename categories freely. Each part belongs to one category; picking it for another moves it.

## History (long-term reports)

The **History** page (under Spending) has twelve reports for tracking change over time; pick one from the row at the top:

- **This year vs. last**: spending per category against the same dates a year earlier, biggest changes first (starts on the longest comparison your history fully covers).
- **Net worth by group**: bank, savings, investments, stocks, house, cards, mortgage at each month end (the house and mortgage can be left off the chart so the rest is readable).
- **Fixed vs. flexible**: recurring bills (from Bills & recurring) vs. everything else each month, and bills as a share of income.
- **Bill prices**: every recurring bill's first and latest price, each increase, and its cost over the last year.
- **Portfolio vs. money in**: what's been invested against what it was worth, with monthly closing prices from Yahoo Finance, overall or per account.
- **Seasonal pattern**: average spending per category in each month of the year, as a heat map, with what to set aside monthly.
- **Merchant history**: one store's spending, visits and average purchase per month.
- **Budget track record**: each budget's last 12 full months (over / close / under), typical spending and a suggested budget.
- **Lowest balance**: how close chequing got to zero in each pay period.
- **Income**: monthly income by source or person, with yearly totals and year-on-year changes.
- **Mortgage by year**: interest vs. principal and the year-end balance, plus home equity if your house value is on Net worth.
- **Reimbursement timing**: how long each business takes to pay back, and what's waited longest.

## Reimbursements (expenses a business pays back)

On **Reimbursements**, add each business that pays you back (an employer, a client) with text its payments contain on your statement, e.g. `ACME CORP EXP`. Then mark the categories they cover (the **Paid back by** column on **Categories**, e.g. "Work expenses"). On **Transactions**, a small **Paid back?** box appears under the category only for transactions in a covered category, so one can be set to **Not paid back (personal)**.

When their payment comes in (checked after every import, or with **Check for payments**), it's filed against what they owe, oldest first, in the same categories (split when it covers more than one). So the spending pushes those budgets up and the payment brings them back down; paybacks aren't counted as income. Anything paid beyond what's owed goes to their category. The page shows what each business still owes and for which expenses, and the Dashboard shows **Owed to you** while anything is outstanding. You can also mark any money in as **Payback from …** by hand.

## Cash spending

No statement shows what you pay in cash, so add it on **Transactions**: **+ Cash spending** for something paid only in cash, or **Cash** on a card or debit purchase you paid partly in cash (e.g. $60 on debit plus $40 cash at the same shop). Cash spending counts in reports and budgets like any other spending. It's kept on a **Cash** account with a matching "Cash" money in (a transfer, not income), so that account stays at $0 and no bank balance changes. **Remove** takes out both.

## Splitting a transaction

On **Transactions**, click **Split** on any row to divide it across categories (e.g. a Walmart receipt: Groceries $80, Kids $40). Amounts must add up before you can save; **+ rest** fills in the remainder. Reports count each part in its own category. Split transactions don't train auto-categorizing.

## Accounts: VISA, mortgage, savings, TFSA, RRSP

Each imported account gets a type (guessed from its name; change it on **Accounts**). When money leaves chequing for another of your accounts, it takes that account's category:

- **VISA / credit card** → Credit Card Payments, counted as **spending**
- **Mortgage** → Mortgage, counted as **spending**
- **Savings / TFSA / RRSP / investments** → Savings, TFSA, RRSP or Investments, counted as **saved** (category type *Savings*: not income, not spending)

Transfers are recognized by the account's last digits or by the match words you add (e.g. `TFSA, WEALTHSIMPLE`); keyword rules such as `TFSA`, `RRSP`, `RBC VISA` and `MORTGAGE` cover accounts you don't import. If you import the VISA statement too, its "PAYMENT - THANK YOU" cancels out the chequing payment, so purchases aren't counted twice. **Re-apply to existing transactions** re-categorizes anything you haven't confirmed.

Set a **known balance** (from a statement) on an account to anchor the daily balance chart; OFX/QFX imports fill it in automatically.

## Reports

Filter by period (**pay period**, **biweekly**, **monthly**, **annually** or a **custom** range, stepping back and forth with ‹ ›), by account and by category. Pay periods are detected from your Paycheque deposits; use *change* to set them yourself.

- **Account balance & daily money in / out**: end-of-day balance of your chequing account(s), with each day's money in and out underneath. Hover any day for the numbers.
- **Saving vs. under water**: income minus spending per month (or pay period). Hover a bar for income, spending, money moved to savings and savings rate.
- **Where the money goes**: spending from highest to lowest (pareto) by category or merchant, with the share and running total. Rows making up 80% of spending are highlighted. Click a row to see its transactions.

## Mortgage

The page has two parts. **Actual numbers** shows your mortgage as it is: the current rate, how much of the next payment is interest, interest paid this term and this year, the renewal date and balance at renewal, when it will be paid off, a balance graph and the next payments. **What if…** starts as a copy of those numbers that you can change (balance, rate, compounding, payment frequency, payment, years to pay off, a lump sum once or every year, the rate at renewal). It compares the result with your actual numbers side by side, with graphs of the balance and the interest paid. Shortcuts try raising the payment to your limit, accelerated payments, the maximum yearly lump sum, renewing 1% higher, or borrowing $25,000. It warns when you would go over your prepayment limits or break the term early. Fixed rates compound semi-annually as Canadian lenders do; accelerated payments are the monthly payment ÷ 2 or ÷ 4. Nothing in What if… changes your saved mortgage.

## Two people

Set both names on **Settings**. Each account belongs to one person or is joint (**Accounts** → *Whose*), and any transaction can be reassigned on **Transactions** (e.g. one person's purchase on the joint card). Reports can be filtered by person and show **Who spent what**, including each person's fair share of joint spending split by income.

## Savings goals

**Savings goals** tracks targets like an emergency fund or a trip. Progress comes from an account's balance, from money moved into a category since a start date (e.g. *Savings*), or an amount you type. Each goal shows how much you're saving per month lately, how much you need per month (and per 2-week pay) to hit the date, and whether you're on track.

## TFSA & RRSP room

Enter each person's room from CRA My Account or the Notice of Assessment on **TFSA & RRSP room**. Contributions come from transactions in categories tagged TFSA or RRSP (Categories → *Tax*). Each counts for the owner of the TFSA/RRSP account it went to, or the transaction's owner. RRSP contributions count from March to the end of February. The page warns before you go over (TFSA: no allowance; RRSP: $2,000), and **Start next year's TFSA room** adds unused room, this year's withdrawals and the new yearly limit.

## Net worth

**Net worth** adds up bank and investment accounts, stocks (Stocks page) and anything you enter by hand (house, car, a loan), minus credit cards and the mortgage (from the Mortgage page). It charts month-end values and can show everyone or one person plus joint. Untick *In net worth* on Accounts to leave an account out (e.g. a TFSA whose holdings are already on the Stocks page).

## Receipts

Click 📎 on any transaction to attach photos or PDFs (up to 15 MB each), with a note and an optional keep-until date for warranties. They're stored in the database, so backups include them. **Receipts** lists everything and flags tax items (donations, medical, childcare…) that don't have a receipt yet.

## Year-end summary

**Year-end summary** starts with what you need at tax time: RRSP contributions, TFSA contributions, donations, medical, childcare, kids' activities and dues, split by person, with receipt counts and the transactions behind each total. Tag categories for tax on **Categories**. After that comes the year in review: income, spending, savings rate, money moved to savings, net worth change, month by month, spending by category vs. last year, top merchants, biggest purchases, bills and subscriptions, mortgage interest vs. principal, and goals. **Print** gives a clean printout; **Download Excel** gives a workbook with every tax line.

## Export & backups

**Settings → Download your data** exports everything to an Excel workbook (transactions, accounts, budgets, bills, goals, room, net worth by month, mortgage schedule, stock trades).

The app backs the database up automatically (daily by default) while it's running, copying it to `Budget_<date>_<time>.db` in a `Backups` folder next to the data unless you pick another. Old backups are removed after 30 days. Change this, or **Back up now**, on **Settings**, which also lists recent backups and how to restore one (close the app and put the backup in place of `Budget.db`).

## Signing in

Everyone signs in, on this PC too, with the app's own users (not Windows accounts). The first time you open the app on this PC it asks you to create the first user; more users, password resets and unlocking are on **Settings → Users and devices**, and you can change your own password under **Your account**. **Sign out** is at the top right.

How passwords are protected:

- Passwords are never stored, only a salted PBKDF2-HMAC-SHA512 hash with 210,000 iterations (OWASP's recommendation), compared in constant time. Older hashes are upgraded automatically at the next sign-in.
- At least 12 characters; common and easily guessed passwords, and ones containing the user name, are refused. No forced symbols: a few unrelated words is strongest.
- Five wrong passwords lock that account for 15 minutes; twenty from one device lock that device out. Error messages never reveal whether a user name exists.
- Changing a password, or removing a user, signs them out everywhere (browsers and phones).
- Sessions end when the browser closes or after 12 idle hours. Cookies are HttpOnly and SameSite=Strict, every form carries an anti-forgery token, and pages can't be framed by other sites.
- The first user can only be created from this PC.

## Demo data

Tick **Show demo data** when signing in to see a made-up household instead of your own numbers, for showing the app to other people. A yellow **DEMO DATA** badge shows at the top the whole time. Demo data lives in its own database file (`Budget_Demo.db`), so nothing you do in demo mode touches your real data; **Settings → Reset demo data** regenerates it. User management and backups are hidden in demo mode.

## Phones and other devices

Other devices can use the app while it runs on this PC, but **only from your home network** (the same local network as the PC) and only after signing in. Requests from anywhere else, such as a router port-forward or a VPN, are refused even with the right password.

1. On **Settings → Users and devices**, add a user for each person.
2. Start the app with `dotnet run --launch-profile phone` (or pick **phone** in Visual Studio) so it listens on the home network.
3. Once, in PowerShell as administrator: `New-NetFirewallRule -DisplayName "Budget app" -Direction Inbound -Protocol TCP -LocalPort 5193 -Profile Private -Action Allow`. Your Wi-Fi must be a *Private* network in Windows.
4. In the phone app, enter the PC's address from Settings (e.g. `192.168.1.20`). The first time, it shows a **security code**: sign in only if it matches the one on Settings. Or use a phone browser at the `https://` address shown on Settings.

Settings lists each signed-in phone with **Sign out**. Changing a user's password or removing the user signs out all their devices.

**Encryption.** In phone mode the home network only gets https, so passwords and data are encrypted on the Wi-Fi; this PC's own browser keeps using `http://localhost` (which never leaves the PC). The certificate is the app's own, made once and kept in your Windows certificate store (Current User → Personal, "Budget app phone link"). The phone app pins it after you compare the security code, so another device on the Wi-Fi can't pretend to be the PC. A phone *browser* warns that the connection isn't private because it doesn't know this certificate; check the address and continue. If the PC's address on the network changes, restart the app.

### API for the phone app

JSON over https on the same port. Sign in with `POST /api/auth/login` `{ "userName", "password", "deviceName" }` to get a token (valid 90 days), then send `Authorization: Bearer <token>` with every call:

| | |
|---|---|
| `GET /api/me`, `POST /api/auth/logout` | who's signed in; sign this phone out |
| `GET /api/dashboard` | this month's in/out, lowest balance before payday, budgets to watch, top spending |
| `GET /api/transactions?from&to&search&categoryId&accountId&review&page&pageSize` | transactions, newest first |
| `PUT /api/transactions/{id}/category` `{ "categoryId" }` | change a category; may offer to apply it to similar ones (`POST /api/transactions/apply-similar`) |
| `GET/POST /api/transactions/{id}/receipts`, `GET/DELETE /api/receipts/{id}` | list, upload (multipart `file`), open or remove receipts |
| `GET /api/categories`, `/api/accounts` | lists for pickers |
| `GET /api/reports/summary?from&to` | totals, spending by category, month by month |
| `GET /api/budgets`, `/api/bills?days`, `/api/goals`, `/api/net-worth`, `/api/mortgage` | the matching pages' numbers |

## Stocks

**Importing trades:** on **Stocks**, export your account's activity or transaction history from your broker as CSV or Excel (RBC Direct Investing, Questrade, Wealthsimple and most others work) and pick the file under **Import trades from your broker**. Columns are recognised by name; only buys and sells are kept (dividend reinvestments count as buys), with dividends, deposits and fees skipped and counted. Missing prices are worked out from the total, and Canadian symbols get Yahoo's `.TO` ending so prices refresh (switch that off if you prefer). You see every trade before importing; ones already recorded are skipped, and a warning appears if a symbol ends up with more sold than bought (older history missing).

Record buys and sells. Prices are fetched from Yahoo Finance (no API key; may be delayed ~15 minutes) when the Stocks page opens, when you add a new symbol, or with **Refresh prices**. Use Yahoo symbols: `RY.TO` for TSX, `AAPL` for US. You can still type a price by hand. Yahoo's endpoint is unofficial and could change; if fetching stops working, manual prices still work. Positions use average cost (ACB) including fees. "Annual return" is a money-weighted return (XIRR); per-trade "per year" is the price change since the trade, compounded annually.

## Schema changes

```
cd BudgetApp
dotnet tool restore
dotnet ef migrations add <Name>
```

Migrations are applied automatically on startup.
