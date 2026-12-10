using System.Globalization;

namespace Zonit.Extensions.Ai.Tests;

/// <summary>
/// Turns a <c>double</c> test literal (attribute arguments cannot be <c>decimal</c>) into the
/// decimal it was written as.
/// </summary>
/// <remarks>
/// Not <c>(decimal)value</c>: since .NET 11 that conversion is exact, so <c>(decimal)0.4</c> is
/// 0.4000000000000000222044604925 (the nearest double), where .NET 10 rounded it to 0.4. The
/// shortest round-trip string of the double is the literal as written, and parsing it gives the
/// decimal the test means on every runtime.
/// </remarks>
internal static class TestDecimal
{
    public static decimal From(double value) =>
        decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
}
