using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>What both emulators ask of <c>WithEagerServices</c> before they look into their own catalog.</summary>
internal static class AwsServiceRequirements
{
    internal static void ValidateArguments(AwsEmulatorService[] services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var invalidIndex = Array.FindIndex(services, static service => !Enum.IsDefined(service));

        if (invalidIndex >= 0)
        {
            var invalid = services[invalidIndex];
            throw new ArgumentOutOfRangeException(nameof(services), invalid, $"Unknown AWS emulator service value '{invalid}'.");
        }
    }

    /// <summary>A catalog describes one image. Docker Hub has three spellings, and a digest names another image than a tag.</summary>
    internal static bool Matches(ContainerImageAnnotation image, string name, string tag) =>
        image.Registry is null or "docker.io" or "index.docker.io"
        && string.Equals(image.Image, name, StringComparison.Ordinal)
        && string.Equals(image.Tag, tag, StringComparison.Ordinal)
        && image.SHA256 is null;
}
