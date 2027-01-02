using Renci.SshNet;
using System.Text;
using System.Text.RegularExpressions;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Integrations.Keenetic;

/// <summary>
/// The command line of the router as a person sees it: the prompt, a command, its answer, the prompt again. The router does not
/// answer to commands sent without a terminal (<c>ssh router "show version"</c>).
/// </summary>
internal sealed partial class KeeneticShell : IDisposable
{
    // The router must neither wrap a line nor stop after a page; a client of Wi-Fi takes about 45 lines.
    private const int TerminalColumns = 1000;
    private const int TerminalRows = 10_000;

    private const string Prompt = "(config)>";

    private static readonly TimeSpan readDelay = TimeSpan.FromMilliseconds(20);

    private readonly SshClient client;
    private ShellStream? stream;

    private KeeneticShell(SshClient client)
    {
        this.client = client;
    }

    public static async Task<KeeneticShell> OpenAsync(KeeneticOptions options, CancellationToken cancellationToken)
    {
        var shell = new KeeneticShell(new SshClient(options.Address, options.Port, options.User, options.Password));
        string? strangerKey = null;

        try
        {
            shell.client.HostKeyReceived += (_, e) =>
            {
                e.CanTrust = e.FingerPrintSHA256 == options.HostKeyFingerprint.Replace("SHA256:", "").TrimEnd('=');
                if (!e.CanTrust)
                    strangerKey = $"{e.HostKeyName} SHA256:{e.FingerPrintSHA256}";
            };

            await shell.client.ConnectAsync(cancellationToken);
            shell.stream = shell.client.CreateShellStream("xterm", TerminalColumns, TerminalRows, 0, 0, 4096);
            await shell.ReadAsync(x => x.EndsWith(Prompt, StringComparison.Ordinal), cancellationToken);
            return shell;
        }
        catch (Exception e)
        {
            shell.Dispose();
            if (strangerKey != null)
                throw new InvalidOperationException(T($"the key of the router is not Keenetic:HostKeyFingerprint: {strangerKey}"), e);
            throw;
        }
    }

    /// <returns> The answer without the prompts; the command comes first, as the router repeats it. </returns>
    /// <exception cref="InvalidOperationException"> The router refused the command. </exception>
    public async Task<string> ExecuteAsync(string command, CancellationToken cancellationToken)
    {
        stream!.Write(command + "\r");
        // On a line of its own: while the command is typed, the router may draw the prompt again.
        var answer = await ReadAsync(x => x.EndsWith("\n" + Prompt, StringComparison.Ordinal), cancellationToken);
        answer = answer[..^Prompt.Length];

        // "Network::RoutingTable error[852002]: ..."
        return answer.Split('\n').FirstOrDefault(x => x.Contains(" error[", StringComparison.Ordinal)) is { } error
            ? throw new InvalidOperationException(T($"the router refused: {error.Trim()}"))
            : answer;
    }

    private async Task<string> ReadAsync(Func<string, bool> isComplete, CancellationToken cancellationToken)
    {
        using var received = new MemoryStream();
        var buffer = new byte[4096];

        while (true)
        {
            if (!stream!.DataAvailable)
            {
                await Task.Delay(readDelay, cancellationToken);
                continue;
            }

            received.Write(buffer, 0, stream.Read(buffer, 0, buffer.Length));

            var text = EscapeSequence().Replace(Encoding.UTF8.GetString(received.ToArray()), "").Replace("\r", "").TrimEnd(' ');
            if (isComplete(text))
                return text;
        }
    }

    public void Dispose()
    {
        stream?.Dispose();
        client.Dispose();
    }

    /// <summary> Colors and moves of the cursor. </summary>
    [GeneratedRegex(@"\x1b\[[0-9;?]*[A-Za-z]")]
    private static partial Regex EscapeSequence();
}
