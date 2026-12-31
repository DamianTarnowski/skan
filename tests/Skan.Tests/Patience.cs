using System.Globalization;

namespace Skan.Tests;

/// <summary>Limits of time are there to catch work without end, not a busy machine: SKAN_TESTS_PATIENCE=5 makes all of them five times as long.</summary>
internal static class Patience
{
    private static readonly double Times = double.TryParse(Environment.GetEnvironmentVariable("SKAN_TESTS_PATIENCE"), CultureInfo.InvariantCulture, out var times) && times >= 1 ? times : 1;

    public static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(seconds * Times);
}
