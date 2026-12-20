using Aspire.Hosting.LocalStack.Azure;

#pragma warning disable IDE0130
namespace Aspire.Hosting;
#pragma warning restore IDE0130

/// <summary>
/// Fluent extension methods for <see cref="FlociAzureHostingOptions"/>.
/// </summary>
public static class FlociAzureHostingOptionsExtensions
{
    /// <summary>
    /// Sets whether the Floci Azure emulator is enabled.
    /// </summary>
    /// <param name="options">The hosting options instance.</param>
    /// <param name="enabled"><see langword="true"/> to enable the emulator; <see langword="false"/> to disable it.</param>
    /// <returns>The same <paramref name="options"/> instance for chaining.</returns>
    public static FlociAzureHostingOptions WithEnabled(this FlociAzureHostingOptions options, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.Enabled = enabled;
        return options;
    }
}
