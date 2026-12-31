using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aspire.Hosting.LocalStack.LocalStack;

namespace LocalStack.Tools;

internal static partial class DockerHubReleaseDrift
{
    internal static async Task<int> CheckAsync(HttpClient client, TextWriter output, CancellationToken cancellationToken)
    {
        var current = LocalStackRuntimeCatalog.Production.Current;
        var pinned = ParseRelease(current.Tag)
            ?? throw new InvalidDataException("The current LocalStack pin must use a date-based release tag.");
        var tags = new List<string>();
        try
        {
            var page = 1;
            bool hasNext;
            do
            {
                // Request each page from the fixed API endpoint instead of following a URL from its response.
                var url = new Uri(string.Create(CultureInfo.InvariantCulture,
                    $"https://hub.docker.com/v2/repositories/{current.Image}/tags/?page_size=100&page={page}"));
                using var response = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    throw new HttpRequestException("Docker Hub did not return HTTP 200.", null, response.StatusCode);
                }

                var pageContent = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var document = JsonDocument.Parse(pageContent);
                var root = document.RootElement;
                tags.AddRange(root.GetProperty("results").EnumerateArray().Select(row => row.GetProperty("name").GetString()
                    ?? throw new InvalidDataException("Docker Hub returned an unnamed LocalStack tag.")));
                hasNext = root.GetProperty("next").ValueKind != JsonValueKind.Null;
                page++;
            }
            while (hasNext);
        }
        catch (Exception error) when (error is HttpRequestException or KeyNotFoundException
            || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new InvalidDataException("Could not read LocalStack release tags from Docker Hub.", error);
        }

        var latest = SelectNewestRelease(tags)
            ?? throw new InvalidDataException("Docker Hub returned no date-based LocalStack releases.");

        if (ParseRelease(latest) > pinned)
        {
            await output.WriteLineAsync($"::error::LocalStack {latest} is newer than the pinned release {current.Tag}.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync($"Pinned LocalStack release {current.Tag}. Newest Docker Hub release: {latest}.".AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    internal static string? SelectNewestRelease(IEnumerable<string> tags) => tags
        .Select(tag => new { Tag = tag, Release = ParseRelease(tag) })
        .Where(candidate => candidate.Release is not null)
        .MaxBy(candidate => candidate.Release)?.Tag;

    private static Version? ParseRelease(string? tag) =>
        tag is not null && ReleaseTag().IsMatch(tag) && Version.TryParse(tag, out var release) && release.Minor is >= 1 and <= 12
            ? release
            : null;

    // The tag comes from Docker Hub, so the limit stays although the pattern is simple.
    [GeneratedRegex(@"\A[0-9]{4}\.[0-9]{1,2}\.[0-9]+\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ReleaseTag();
}
