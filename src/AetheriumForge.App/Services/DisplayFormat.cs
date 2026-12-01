using System.Globalization;
using AetheriumForge.Core.Pipeline;

namespace AetheriumForge.App.Services;

/// <summary>
/// The one place the app formats numbers and durations for people: counts in the current culture (so 4,178 or 4.178, never both on one
/// screen) and every ETA through <see cref="EtaFormatter"/> (header, sidebar, status bar and the Style estimate).
/// </summary>
public static class DisplayFormat
{
    /// <summary>Formats a count with the current culture's group separator, for example <c>4,178</c>.</summary>
    /// <param name="value">The count.</param>
    /// <returns>The text.</returns>
    public static string Count(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>Formats a number with the current culture and <paramref name="format"/>.</summary>
    /// <param name="value">The value.</param>
    /// <param name="format">A .NET numeric format, for example <c>0.00</c>.</param>
    /// <returns>The text.</returns>
    public static string Number(double value, string format) => value.ToString(format, CultureInfo.CurrentCulture);

    /// <summary>Formats an estimated time left (<see cref="EtaFormatter"/>: <c>~2 h 15 min</c>, <c>~1 d 11 h</c>).</summary>
    /// <param name="eta">The estimate, or <see langword="null"/>.</param>
    /// <returns>The text.</returns>
    public static string Eta(TimeSpan? eta) => EtaFormatter.Format(eta);
}
