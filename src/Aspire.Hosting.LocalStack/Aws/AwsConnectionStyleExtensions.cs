// ReSharper disable CheckNamespace

using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack;
using Aspire.Hosting.LocalStack.Aws.Annotations;

#pragma warning disable IDE0130
namespace Aspire.Hosting;
#pragma warning restore IDE0130

/// <summary>Selects the connection style of a workload that the AWS cloud emulator auto-wires.</summary>
public static class AwsConnectionStyleExtensions
{
    /// <summary>Selects the connection style this workload gets from the enabled AWS cloud emulator.</summary>
    /// <typeparam name="T">The workload resource type.</typeparam>
    /// <param name="builder">The workload resource builder.</param>
    /// <param name="style">The connection style. It wins over the emulator's option and the default for the workload type.</param>
    /// <returns>The workload resource builder.</returns>
    /// <remarks>
    /// Selecting a style also auto-wires a container that has no other signal. A later call replaces an earlier one.
    /// The Lambda test tool and the API Gateway emulator ignore the style: they receive the emulator's credentials and
    /// region and no endpoint.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="style"/> is not a defined value.</exception>
    [AspireExport]
    public static IResourceBuilder<T> WithAwsConnectionStyle<T>(this IResourceBuilder<T> builder, AwsConnectionStyle style)
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (!Enum.IsDefined(style))
        {
            throw new ArgumentOutOfRangeException(nameof(style), style, "The connection style is not a defined value.");
        }

        return builder.WithAnnotation(new AwsConnectionStyleAnnotation(style), ResourceAnnotationMutationBehavior.Replace);
    }
}
