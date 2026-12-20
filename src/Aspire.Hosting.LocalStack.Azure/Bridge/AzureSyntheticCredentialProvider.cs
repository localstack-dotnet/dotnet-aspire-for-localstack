using System.Text.Json;
using Aspire.Hosting.Azure;
using Azure.Core;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Supplies a synthetic unsigned JWT with a deterministic object id (<c>oid</c>) and <c>idtyp=app</c>
/// for local ARM provisioning and Aspire's local principal lookup, rejecting any unexpected or public cloud scope.
/// </summary>
internal sealed class AzureSyntheticCredentialProvider : TokenCredential, ITokenCredentialProvider
{
    internal const string GraphPrincipalScope = "https://graph.windows.net/.default";
    internal const string DefaultSyntheticPrincipalId = "22222222-2222-4222-8222-222222222222";

    private readonly Func<string> _getAllowedArmScope;
    private readonly string _jwt;

    internal AzureSyntheticCredentialProvider(Func<string> getAllowedArmAudience, string principalId = DefaultSyntheticPrincipalId)
    {
        ArgumentNullException.ThrowIfNull(getAllowedArmAudience);
        ArgumentException.ThrowIfNullOrWhiteSpace(principalId);

        _getAllowedArmScope = () => $"{getAllowedArmAudience().TrimEnd('/')}/.default";
        _jwt = $"{EncodeSegment(new { alg = "none", typ = "JWT" })}.{EncodeSegment(new { oid = principalId, idtyp = "app", app_displayname = "localstack-aspire-azure" })}.";
    }

    public TokenCredential TokenCredential => this;

    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
        IssueToken(requestContext, cancellationToken);

    public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
        ValueTask.FromResult(IssueToken(requestContext, cancellationToken));

    private AccessToken IssueToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var allowedArmScope = _getAllowedArmScope();
        if (requestContext.Scopes is not [var scope]
            || (!string.Equals(scope, allowedArmScope, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(scope, GraphPrincipalScope, StringComparison.OrdinalIgnoreCase)))
        {
            var requested = string.Join(", ", requestContext.Scopes);
            throw new InvalidOperationException(
                $"Local Azure synthetic credential rejected unexpected token scope(s): '{requested}'. Allowed scopes: '{allowedArmScope}', '{GraphPrincipalScope}'.");
        }

        return new AccessToken(_jwt, DateTimeOffset.UtcNow.AddHours(1));
    }

    private static string EncodeSegment<T>(T value) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
