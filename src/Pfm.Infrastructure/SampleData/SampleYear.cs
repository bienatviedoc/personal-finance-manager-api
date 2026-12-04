using Pfm.Domain;
using Pfm.Domain.Accounts;
using Pfm.Domain.Budgets;
using Pfm.Domain.ExchangeRates;
using Pfm.Domain.Transactions;

namespace Pfm.Infrastructure.SampleData;

/// <summary>
/// A year of a sample user's money, up to today: what <see cref="SampleDataSeeder"/> saves. Most accounts are in
/// the user's base currency; one is in another (<see cref="OtherCurrency"/>), converted at the stored rates the
/// year is made with, as the app converts them. A loan is paid off every month, and an account the user stopped
/// using a few months in is archived, its transactions kept and its balance never below zero.
/// </summary>
internal sealed class SampleYear
{
    /// <summary>What the archived account opens with, and moves to Everyday each month until it is last used.</summary>
    private const decimal ArchivedAccountOpening = 5_000_000;

    private const decimal MovedFromArchivedAccount = 1_000_000;

    /// <summary>How many months the archived account is used, from the first day of the year, before it is archived.</summary>
    private const int ArchivedAccountMonthsUsed = 3;

    /// <summary>The day of the month the archived account's money is moved to Everyday.</summary>
    private const int MovedFromArchivedAccountOnDay = 7;

    private readonly DateOnly _today;
    private readonly Currency _currency;
    private readonly DateTimeOffset _now;
    private readonly Dictionary<string, Category> _categories;
    private readonly Random _random = new(49);
    private readonly Account _everyday;
    private readonly Account _savings;
    private readonly Account _creditCard;
    private readonly Account _cash;
    private readonly Account _otherCurrencyAccount;
    private readonly Account _loan;
    private readonly Account _archivedAccount;

    /// <summary>The day the archived account was last used, before it was archived.</summary>
    private readonly DateOnly _archivedAccountLastUsedOn;

    /// <summary>The days the archived account's money is moved to Everyday: once a month until it is last used.</summary>
    private readonly HashSet<DateOnly> _movedFromArchivedAccountOn;

    /// <summary>The stored rates from <see cref="OtherCurrency"/> into the base currency for the year, earliest first.</summary>
    private readonly IReadOnlyList<ExchangeRate> _toBaseCurrency;

    /// <summary>
    /// What everyday spending can still take from the archived account: its opening balance less every move to
    /// Everyday, so however many transactions are seeded it is never overdrawn. A refund does not add to it.
    /// </summary>
    private decimal _archivedAccountLeftToSpend;

    /// <param name="categories">The user's categories: the default set, in English.</param>
    /// <param name="toBaseCurrency">
    /// The stored rates from <see cref="OtherCurrencyThan"/> the base currency into it that apply to any day of the
    /// year, earliest first, as the repository lists them once <see cref="MadeUpExchangeRates"/> are stored: what
    /// the account in that currency is sized and converted at.
    /// </param>
    public SampleYear(
        DateOnly today, Currency currency, DateTimeOffset now, IReadOnlyList<Category> categories, IReadOnlyList<ExchangeRate> toBaseCurrency)
    {
        ArgumentNullException.ThrowIfNull(toBaseCurrency);
        _today = today;
        _currency = currency;
        _now = now;
        _categories = categories.ToDictionary(category => category.Name);
        _toBaseCurrency = toBaseCurrency;
        From = FirstDayUpTo(today);
        OtherCurrency = OtherCurrencyThan(currency);

        var institution = Institution.Create("Vietcombank", Color.Parse("#16a34a"), logoKey: null, now);
        var cardIssuer = Institution.Create("Techcombank", Color.Parse("#dc2626"), logoKey: null, now);
        Institutions = [institution, cardIssuer];
        _everyday = Account.Create("Everyday", AccountType.Current, institution.Id, currency, 20_000_000, From, now);
        _savings = Account.Create("Savings", AccountType.Savings, institution.Id, currency, 100_000_000, From, now);
        _creditCard = Account.Create(
            "Credit card", AccountType.CreditCard, cardIssuer.Id, currency, 0, From, now, Last4Digits.Parse("4242"), new CreditCardTerms(50_000_000, 25, 10));
        _cash = Account.Create("Cash", AccountType.Cash, institutionId: null, currency, 2_000_000, From, now);
        _otherCurrencyAccount = Account.Create($"{OtherCurrency} account", AccountType.Current, institution.Id, OtherCurrency, 1_500, From, now);
        _loan = Account.Create("Home loan", AccountType.Loan, institution.Id, currency, 200_000_000, From, now);
        _archivedAccount = Account.Create("Old current account", AccountType.Current, cardIssuer.Id, currency, ArchivedAccountOpening, From, now);
        _archivedAccountLastUsedOn = From.AddMonths(ArchivedAccountMonthsUsed);
        _archivedAccount.Archive(now);
        _movedFromArchivedAccountOn =
        [
            .. Enumerable.Range(0, ArchivedAccountMonthsUsed + 1)
                .Select(months => new DateOnly(From.Year, From.Month, MovedFromArchivedAccountOnDay).AddMonths(months))
                .Where(date => date >= From && date < _archivedAccountLastUsedOn),
        ];
        _archivedAccountLeftToSpend = ArchivedAccountOpening - (MovedFromArchivedAccount * _movedFromArchivedAccountOn.Count);
        Accounts = [_everyday, _savings, _creditCard, _cash, _otherCurrencyAccount, _loan, _archivedAccount];
        Budgets = [.. MakeBudgets()];
    }

    /// <summary>The first day of the year: a year ago tomorrow.</summary>
    public DateOnly From { get; }

    public IReadOnlyList<Institution> Institutions { get; }

    public IReadOnlyList<Account> Accounts { get; }

    public IReadOnlyList<Budget> Budgets { get; }

    /// <summary>The currency of the one account not in the base currency.</summary>
    public Currency OtherCurrency { get; }

    /// <summary>The first day of the year that ends today: a year ago tomorrow.</summary>
    public static DateOnly FirstDayUpTo(DateOnly today) => today.AddYears(-1).AddDays(1);

    /// <summary>The currency of the account not in the base currency: dollars, or euros for a user whose base currency is the dollar.</summary>
    public static Currency OtherCurrencyThan(Currency baseCurrency) => baseCurrency == Currency.USD ? Currency.EUR : Currency.USD;

    /// <summary>
    /// A made-up rate between every pair of currencies for every day of the year that ends today, gently moving, so
    /// the account in the other currency converts without the rate source. A day already stored keeps the rate
    /// it has (decision record 0003, amendment).
    /// </summary>
    public static IReadOnlyList<ExchangeRate> MadeUpExchangeRates(DateOnly today)
    {
        var rates = new List<ExchangeRate>();
        for (var day = FirstDayUpTo(today); day <= today; day = day.AddDays(1))
        {
            rates.AddRange(ExchangeRate.BetweenEvery(Currency.USD, day, QuotesOn(day)));
        }

        return rates;
    }

    /// <summary>What a US dollar is worth on a day, in dong and euros: about 25,000 and 0.92, moving a little from day to day.</summary>
    private static Dictionary<Currency, decimal> QuotesOn(DateOnly date) => new()
    {
        [Currency.VND] = Math.Round(25_000m + (decimal)(400 * Math.Sin(date.DayNumber / 30.0)), 2),
        [Currency.EUR] = Math.Round(0.92m + (decimal)(0.02 * Math.Sin(date.DayNumber / 45.0)), 4),
    };

    private static readonly (string Category, decimal Amount)[] MonthlyBudgets =
    [
        ("Food & drink", 6_000_000), ("Transport", 1_500_000), ("Housing", 10_000_000), ("Shopping", 2_000_000),
        ("Health", 800_000), ("Entertainment", 1_000_000),
    ];

    /// <summary>The year's transactions, in no order, each leg of a transfer on its own.</summary>
    /// <param name="count">How many; left out, a few a day on top of the monthly ones.</param>
    public IEnumerable<Transaction> Transactions(int? count)
    {
        var monthly = Monthly().ToList();
        foreach (var transaction in monthly)
        {
            yield return transaction;
        }

        var everyday = count is { } wanted ? wanted - monthly.Count : -1;
        if (everyday >= 0)
        {
            var days = _today.DayNumber - From.DayNumber + 1;
            for (var i = 0; i < everyday; i++)
            {
                yield return Everyday(From.AddDays(_random.Next(days)));
            }

            yield break;
        }

        for (var day = From; day <= _today; day = day.AddDays(1))
        {
            for (var i = _random.Next(1, 5); i > 0; i--)
            {
                yield return Everyday(day);
            }
        }
    }

    private IEnumerable<Budget> MakeBudgets()
    {
        foreach (var month in BudgetMonth.Spanning(From, _today))
        {
            var budgeted = new List<Guid>();
            foreach (var (name, amount) in MonthlyBudgets)
            {
                var category = _categories[name];
                var subcategories = _categories.Values.Where(sub => sub.ParentId == category.Id).Select(sub => sub.Id).ToList();
                yield return Budget.Set(
                    new BudgetCategory(category.Id, category.ParentId, subcategories, category.Kind == CategoryKind.Expense, category.IsArchived),
                    month, amount, _currency, budgeted, _now);
                budgeted.Add(category.Id);
            }
        }
    }

    /// <summary>
    /// What comes round every month: pay, bills, saving, paying off the credit card and the loan, and work paid in
    /// the other currency. Until the archived account is last used, its money is moved to Everyday.
    /// </summary>
    private IEnumerable<Transaction> Monthly()
    {
        for (var month = new DateOnly(From.Year, From.Month, 1); month <= _today; month = month.AddMonths(1))
        {
            var bills = new (int Day, Func<DateOnly, IEnumerable<Transaction>> Make)[]
            {
                (1, date => [Record(TransactionType.Expense, _everyday, "Rent", 8_000_000, date, "Landlord", "Monthly rent")]),
                (5, date => [Record(TransactionType.Income, _everyday, "Salary", 30_000_000, date, "Acme Vietnam", null)]),
                (6, date => Transfer(_everyday, _savings, 3_000_000, date, "Saving")),
                (10, date => [Record(TransactionType.Expense, _everyday, "Electricity", Between(500_000, 1_500_000), date, "EVN", null)]),
                (11, date => Transfer(_everyday, _creditCard, 6_000_000, date, "Credit card payment")),
                (12, date => [Record(TransactionType.Expense, _everyday, "Water", Between(120_000, 250_000), date, "Sawaco", null)]),
                (15, date => [Record(TransactionType.Expense, _creditCard, "Internet & phone", 350_000, date, "Viettel", null)]),
                (18, date => [Record(TransactionType.Expense, _creditCard, "Subscriptions", 260_000, date, "Netflix", null)]),
                (28, date => [Record(TransactionType.Income, _savings, "Interest", Between(250_000, 350_000), date, "Vietcombank", null)]),
                (3, date => [Record(TransactionType.Income, _otherCurrencyAccount, "Business", 20_000_000, date, "Upwork", "Freelance work")]),
                (16, date => [Record(TransactionType.Expense, _otherCurrencyAccount, "Subscriptions", 500_000, date, "GitHub", null)]),
                (20, date => Transfer(_everyday, _loan, 5_000_000, date, "Loan repayment")),
                (21, date => [Record(TransactionType.Expense, _loan, "Bank fees", Between(1_200_000, 1_600_000), date, "Vietcombank", "Loan interest")]),
                (MovedFromArchivedAccountOnDay, date => _movedFromArchivedAccountOn.Contains(date)
                    ? Transfer(_archivedAccount, _everyday, MovedFromArchivedAccount, date, "Moving money to Everyday")
                    : []),
            };
            foreach (var (day, make) in bills)
            {
                var date = month.AddDays(day - 1);
                if (date >= From && date <= _today)
                {
                    foreach (var transaction in make(date))
                    {
                        yield return transaction;
                    }
                }
            }
        }
    }

    private sealed record Spending(string Category, decimal Least, decimal Most, params string[] Payees);

    private static readonly Spending[] Spendings =
    [
        new("Groceries", 80_000, 900_000, "WinMart", "Co.opmart", "Bach Hoa Xanh"),
        new("Groceries", 80_000, 900_000, "WinMart", "Co.opmart", "Bach Hoa Xanh"),
        new("Eating out", 50_000, 500_000, "Pho 24", "Com Tam Ba Ghien", "Pizza 4P's"),
        new("Eating out", 50_000, 500_000, "Pho 24", "Com Tam Ba Ghien", "Pizza 4P's"),
        new("Coffee", 29_000, 95_000, "Highlands Coffee", "The Coffee House", "Phuc Long"),
        new("Coffee", 29_000, 95_000, "Highlands Coffee", "The Coffee House", "Phuc Long"),
        new("Fuel", 50_000, 200_000, "Petrolimex"),
        new("Taxi & ride-hailing", 20_000, 250_000, "Grab", "Be", "Xanh SM"),
        new("Parking", 5_000, 30_000, "Parking"),
        new("Clothes", 200_000, 2_000_000, "Uniqlo", "Zara"),
        new("Household", 100_000, 3_000_000, "Dien May Xanh", "Shopee"),
        new("Medicine", 30_000, 500_000, "Pharmacity", "Long Chau"),
        new("Movies & events", 90_000, 400_000, "CGV"),
        new("Books & courses", 80_000, 600_000, "Fahasa", "Tiki"),
        new("Gifts & donations", 100_000, 1_000_000, "Gift"),
        new("Personal care", 50_000, 600_000, "Guardian"),
    ];

    /// <summary>One everyday expense on a day: most often bought outright, now and then split or a refund.</summary>
    private Transaction Everyday(DateOnly date)
    {
        var spending = Spendings[_random.Next(Spendings.Length)];
        var pick = _random.Next(20);
        var price = Between(spending.Least, spending.Most);
        var account = pick switch
        {
            < 3 when date <= _archivedAccountLastUsedOn && price <= _archivedAccountLeftToSpend => _archivedAccount,
            < 10 => _everyday,
            < 16 => _creditCard,
            < 18 => _cash,
            _ => _otherCurrencyAccount,
        };
        if (account == _archivedAccount)
        {
            _archivedAccountLeftToSpend -= price;
        }

        var amount = AmountIn(account, price, date);
        var payee = spending.Payees[_random.Next(spending.Payees.Length)];
        var roll = _random.Next(100);
        if (roll < 5 && spending.Category == "Groceries")
        {
            var household = Math.Round(amount.Amount / 3, account.Currency.DecimalPlaces());
            return Convert(Transaction.RecordSplit(
                TransactionType.Expense, amount, date,
                [new SplitLine(_categories["Groceries"], amount.Amount - household), new SplitLine(_categories["Household"], household, "Cleaning")],
                payee, note: null, Now));
        }

        if (roll < 2)
        {
            return Convert(Transaction.Record(TransactionType.Expense, amount, date, _categories[spending.Category], payee, "Returned", Now, isRefund: true));
        }

        return Convert(Transaction.Record(
            TransactionType.Expense, amount, date, _categories[spending.Category], payee, roll < 10 ? "Shared with friends" : null, Now));
    }

    /// <summary>The moment every sample transaction is recorded at.</summary>
    private Moment Now => new(_today, _now);

    /// <param name="amount">In the base currency's terms: an amount in the other currency is about what this is worth.</param>
    private Transaction Record(TransactionType type, Account account, string category, decimal amount, DateOnly date, string? payee, string? note) =>
        Convert(Transaction.Record(type, AmountIn(account, amount, date), date, _categories[category], payee, note, Now));

    private IEnumerable<Transaction> Transfer(Account from, Account to, decimal amount, DateOnly date, string note)
    {
        var transfer = Domain.Transactions.Transfer.Record(AmountIn(from, amount, date), AmountIn(to, amount, date), date, note, Now);
        return [Convert(transfer.OutLeg), Convert(transfer.InLeg)];
    }

    /// <summary>
    /// The one way a sample transaction's amount is made. The sample's amounts are in the base currency's terms: one
    /// for the account in the other currency is about what it is worth there at the rate of its date, to the cent
    /// and never nothing.
    /// </summary>
    private AccountAmount AmountIn(Account account, decimal amount, DateOnly date) =>
        new(account.Id, account.Currency, account.Currency == _currency
            ? amount
            : Math.Max(0.5m, Math.Round(amount / RateOn(date).Rate, account.Currency.DecimalPlaces())));

    /// <summary>
    /// Converts into the base currency as the app converts it (<c>CurrencyConversion</c>): at a rate of 1 when
    /// already in it, else at the rate of its date or the nearest earlier day with one, rounded to the base
    /// currency's decimals. The app's conversion reads the rates from the database for each call, which would be a
    /// round trip for every transaction, so the year's rates are read once and looked up with the same
    /// <see cref="ExchangeRate.OnOrBefore"/> the app uses.
    /// </summary>
    private Transaction Convert(Transaction transaction)
    {
        if (transaction.Currency == _currency)
        {
            transaction.ConvertInto(_currency, transaction.Amount, 1m, transaction.Date);
        }
        else
        {
            var rate = RateOn(transaction.Date);
            transaction.ConvertInto(_currency, rate.Convert(transaction.Amount), rate.Rate, rate.Date);
        }

        return transaction;
    }

    /// <summary>The rate from the other currency into the base currency that applies on a day of the year.</summary>
    private ExchangeRate RateOn(DateOnly date) =>
        ExchangeRate.OnOrBefore(_toBaseCurrency, date)
        ?? throw new InvalidOperationException($"No rate from {OtherCurrency} into {_currency} applies on {date:yyyy-MM-dd}; store the year's rates first.");

    /// <summary>A whole thousand between the two.</summary>
    private decimal Between(decimal least, decimal most) => Math.Round((decimal)_random.Next((int)least, (int)most + 1) / 1_000, 0) * 1_000;
}
