#nullable enable

using System.Globalization;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI;

internal static class QuotaPercent
{
    internal const string PrecisionUnavailable = "precision_unrepresentable";

    // The wire and history series use Double. The nearest double is within about 1e-14 points
    // of the decimal, which is not a different reading. A partial balance that lands on 0 or 100 is.
    internal static MetricValue? FromDecimal(decimal percent)
    {
        // Parsing the spelling gives the nearest double; a direct cast can miss it by one ULP.
        var number = double.Parse(percent.ToString(CultureInfo.InvariantCulture), NumberStyles.Float,
            CultureInfo.InvariantCulture);
        return percent is > 0m and < 100m && number is not (> 0d and < 100d)
            ? null : MetricValue.From(number);
    }
}
