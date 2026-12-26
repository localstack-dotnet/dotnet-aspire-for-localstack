using System.Globalization;
using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>The client is connected to the emulator and has no time limit. The name is the chosen or the new queue, bucket or function.</summary>
internal sealed record EmulatorCall(HttpClient Client, ICloudEmulator Emulator, string Name, ExecuteCommandContext Context)
{
    internal InteractionInputCollection Arguments => Context.Arguments;

    internal CancellationToken CancellationToken => Context.CancellationToken;

    internal async Task<ExecuteCommandResult> AskAsync(HttpRequestMessage request, Func<HttpResponseMessage, string, ExecuteCommandResult> read)
    {
        using (request)
        {
            using var response = await Client.SendAsync(request, CancellationToken).ConfigureAwait(false);
            var answer = await response.Content.ReadAsStringAsync(CancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? read(response, answer)
                : CommandResults.Failure(string.Create(CultureInfo.InvariantCulture, $"The emulator refused it with status {(int)response.StatusCode}."), EmulatorAnswers.Cut(answer));
        }
    }
}
