namespace FinancePlanner
{
    public class ExpenseRecord
    {
        public DateTime PeriodStart { get; set; }
        public DateTime PeriodEnd { get; set; }
        public decimal? Amount { get; set; }
        public string Summary { get; set; } = string.Empty;

        public string PeriodLabel => $"{PeriodStart:dd MMMM yyyy} - {PeriodEnd:dd MMMM yyyy}";
        public string AmountLabel => Amount.HasValue ? Amount.Value.ToString("C") : "Amount not detected";
    }
}
