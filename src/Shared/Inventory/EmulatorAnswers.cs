using System.Collections.Immutable;
using System.Text;
using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>
/// What a command answers. The content of a message, an object or a result belongs to the developer, so it goes into the data of the answer:
/// Aspire writes the message of a failed command into the log.
/// </summary>
internal static class EmulatorAnswers
{
    private const int MaxShownMessageLength = 2_000;
    private const int MaxShownResultLength = 10_000;

    internal static async Task<ExecuteCommandResult> AskAsync(EmulatorCall call, HttpRequestMessage request, Func<HttpResponseMessage, string, ExecuteCommandResult> read)
    {
        using (request)
        {
            using var response = await call.Client.SendAsync(request, call.CancellationToken).ConfigureAwait(false);
            var answer = await response.Content.ReadAsStringAsync(call.CancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? read(response, answer) : CommandResults.Failure($"The emulator refused it with status {(int)response.StatusCode}.", Cut(answer));
        }
    }

    internal static ExecuteCommandResult ShowSent(string? id) => Show($"Sent. The id of the message is {id}.");

    internal static ExecuteCommandResult Show(string text) => CommandResults.Success(string.Empty, text, CommandResultFormat.Text, displayImmediately: true);

    internal static string Cut(string text, int length = MaxShownResultLength) => text.Length <= length ? text : $"{text[..length]}\n(cut here: {length} of {text.Length} characters)";

    internal static ExecuteCommandResult ShowMessages(string queue, int count, ImmutableArray<QueueMessage> messages)
    {
        var text = new StringBuilder().Append(queue).Append(" holds ").Append(count).Append(count == 1 ? " message." : " messages.");
        if (messages.Length < count)
        {
            text.Append(messages.Length == EmulatorCommands.MaxMessages ? $" These are the first {EmulatorCommands.MaxMessages}." : " Those that an app is working on are not shown.");
        }

        text.AppendLine();
        foreach (var message in messages)
        {
            text.AppendLine().Append("--- ").AppendLine(message.Id).AppendLine(Cut(message.Body, MaxShownMessageLength));
        }

        return Show(text.ToString());
    }
}
