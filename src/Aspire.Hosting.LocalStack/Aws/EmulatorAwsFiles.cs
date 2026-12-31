using System.Security.Cryptography;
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

    internal static async Task<EmulatorAwsFiles> WriteAsync(EnvironmentCallbackContext context, AwsEmulatorIdentity identity)
    {
        var store = context.ExecutionContext.Services.GetRequiredService<IAspireStore>();
        var token = identity.SessionToken is { } value ? $"aws_session_token = {value}\n" : string.Empty;
        return new EmulatorAwsFiles(
            await WriteAsync(store, "aws-config", $"[{ProfileName}]\nregion = {identity.Region}\n", context.CancellationToken).ConfigureAwait(false),
            await WriteAsync(store, "aws-credentials",
                $"[{ProfileName}]\naws_access_key_id = {identity.AccessKeyId}\naws_secret_access_key = {identity.SecretAccessKey}\n{token}",
                context.CancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// The store names a file by its content and does not look into one that exists. A program may have changed it, or have it open now, so
    /// this restores it. The file is never empty in between: two processes that restore it at once write the same bytes.
    /// </summary>
    private static async Task<string> WriteAsync(IAspireStore store, string name, string text, CancellationToken cancellationToken)
    {
        var content = Encoding.UTF8.GetBytes(text);
        var path = Create(store, name, content);
        byte[] current;
        using (var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            current = new byte[RandomAccess.GetLength(file)];
            await RandomAccess.ReadAsync(file, current, 0, cancellationToken).ConfigureAwait(false);
        }

        if (!current.AsSpan().SequenceEqual(content))
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            await RandomAccess.WriteAsync(file, content, 0, cancellationToken).ConfigureAwait(false);
            RandomAccess.SetLength(file, content.Length);
        }

        return path;
    }

    /// <summary>
    /// One AppHost can start twice at the same moment, for example in the tests of two target frameworks. Aspire's store looks whether a file
    /// exists and then copies it, without a lock, so one of the two would fail. The processes take turns instead.
    /// </summary>
    private static string Create(IAspireStore store, string name, byte[] content)
    {
        var folder = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(store.BasePath.ToUpperInvariant())));
        using var turn = new Mutex($"aspire-localstack-{folder}", new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
        turn.WaitOne();
        try
        {
            using var stream = new MemoryStream(content);
            return store.GetFileNameWithContent(name, stream);
        }
        finally
        {
            turn.ReleaseMutex();
        }
    }
}
