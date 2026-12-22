using System.Collections.ObjectModel;

namespace FinancePlanner
{
    public class ExpensePeriodGroup
    {
        public DateTime PeriodStart { get; set; }
        public DateTime PeriodEnd { get; set; }
        public ObservableCollection<ExpenseRecord> Expenses { get; } = new();
        public string PeriodLabel => $"{PeriodStart:dd MMMM yyyy} - {PeriodEnd:dd MMMM yyyy}";
        public string TotalLabel => $"₹{Expenses.Where(expense => expense.Amount.HasValue).Sum(expense => expense.Amount!.Value):N2}";
    }
}
