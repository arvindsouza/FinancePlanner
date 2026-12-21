using System.Globalization;
using System.Text.RegularExpressions;

namespace FinancePlanner
{
    public sealed class ExpenseQuery
    {
        public DateTime? StartDate { get; init; }
        public DateTime? EndDate { get; init; }
        public bool IncludeOnlyDebits { get; init; } = true;
        public IReadOnlyList<string> ExcludedDescriptions { get; init; } = Array.Empty<string>();
        public IReadOnlyList<decimal> ExcludedAmounts { get; init; } = Array.Empty<decimal>();

        public static ExpenseQuery Parse(string instruction, int statementYear)
        {
            List<string> excludedDescriptions = new();
            List<decimal> excludedAmounts = new();
            Match exclusionMatch = Regex.Match(
                instruction,
                @"\b(?:exclude|excluding)\b(?<items>.+)$",
                RegexOptions.IgnoreCase);
            if (exclusionMatch.Success)
            {
                foreach (string item in Regex.Split(exclusionMatch.Groups["items"].Value, @"\s*,\s*|\s+and\s+", RegexOptions.IgnoreCase))
                {
                    string cleanedItem = Regex.Replace(item, @"^\s*(?:the\s+)?(?:amount\s+)?|[.!?;:]\s*$", string.Empty, RegexOptions.IgnoreCase).Trim();
                    if (decimal.TryParse(cleanedItem.Replace(",", string.Empty), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal amount))
                    {
                        excludedAmounts.Add(amount);
                    }
                    else if (cleanedItem.Length > 0)
                    {
                        excludedDescriptions.Add(cleanedItem);
                    }
                }
            }

            MatchCollection dates = Regex.Matches(instruction, @"(?<day>\d{1,2})[/-](?<month>\d{1,2})(?:[/-](?<year>\d{2,4}))?");
            DateTime? startDate = null;
            DateTime? endDate = null;
            if (dates.Count >= 2)
            {
                startDate = CreateDate(dates[0], statementYear);
                endDate = CreateDate(dates[1], statementYear);
                if (endDate < startDate)
                {
                    endDate = endDate.Value.AddYears(1);
                }
            }

            return new ExpenseQuery
            {
                StartDate = startDate,
                EndDate = endDate,
                ExcludedDescriptions = excludedDescriptions,
                ExcludedAmounts = excludedAmounts
            };
        }

        private static DateTime CreateDate(Match match, int statementYear)
        {
            int year = match.Groups["year"].Success
                ? int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture)
                : statementYear;
            if (year < 100)
            {
                year += 2000;
            }

            return new DateTime(
                year,
                int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture));
        }
    }
}
