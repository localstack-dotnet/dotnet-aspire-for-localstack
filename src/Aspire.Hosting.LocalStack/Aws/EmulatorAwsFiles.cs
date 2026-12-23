using System.Text;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// The AWS config and credentials files that a host process gets in place of the developer's. They hold one profile with the identity
/// of the emulator, so the program sees no real profile and no real key.
/// </summary>
internal sealed record EmulatorAwsFiles(string Config, string Credentials)
{
    internal const string ProfileName = "default";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    internal static async Task<EmulatorAwsFiles> WriteAsync(EnvironmentCallbackContext context, AwsEmulatorIdentity identity)
    {
        var store = context.ExecutionContext.Services.GetRequiredService<IAspireStore>();
        var token = identity.SessionToken is { } value ? $"aws_session_token = {value}\n" : string.Empty;
        await Gate.WaitAsync(context.CancellationToken).ConfigureAwait(false);
        try
        {
            return new EmulatorAwsFiles(
                await WriteAsync(store, "aws-config", $"[{ProfileName}]\nregion = {identity.Region}\n", context.CancellationToken).ConfigureAwait(false),
                await WriteAsync(store, "aws-credentials",
                    $"[{ProfileName}]\naws_access_key_id = {identity.AccessKeyId}\naws_secret_access_key = {identity.SecretAccessKey}\n{token}",
                    context.CancellationToken).ConfigureAwait(false));
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<string> WriteAsync(IAspireStore store, string name, string content, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        var path = store.GetFileNameWithContent(name, stream);

        // The store names a file by its content and does not look into one that exists. A program may have changed it.
        if (await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false) != content)
        {
            await File.WriteAllTextAsync(path, content, cancellationToken).ConfigureAwait(false);
        }

        return path;
    }
}
