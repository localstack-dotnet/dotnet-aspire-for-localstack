using System.Globalization;

namespace LocalStack.Provisioning.Frontend.Services;

internal static class TimeFormatting
{
    public static string Relative(DateTimeOffset timestamp, DateTimeOffset? now = null)
    {
        var reference = now ?? DateTimeOffset.UtcNow;
        var seconds = Math.Round((reference - timestamp).TotalSeconds, MidpointRounding.ToEven);

        if (seconds < 5)
        {
            return "just now";
        }

        if (seconds < 60)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{seconds:0}s ago");
        }

        var minutes = Math.Round(seconds / 60, MidpointRounding.ToEven);

        if (minutes < 60)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{minutes:0}m ago");
        }

        var hours = Math.Round(minutes / 60, MidpointRounding.ToEven);
        return hours < 24
            ? string.Create(CultureInfo.InvariantCulture, $"{hours:0}h ago")
            : timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }
}
