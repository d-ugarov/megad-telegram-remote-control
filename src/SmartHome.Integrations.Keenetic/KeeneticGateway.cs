using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartHome.Core.Common;
using SmartHome.Core.Network;
using static SmartHome.Core.Common.Texts;

namespace SmartHome.Integrations.Keenetic;

/// <summary> Connects for every operation: it happens when somebody opens the page, a few times a day. </summary>
internal sealed class KeeneticGateway(IOptions<KeeneticOptions> options, ILogger<KeeneticGateway> logger) : INetworkGateway
{
    /// <summary> For the whole operation: the bot handles the presses one by one, and a dead router must not hold up the light. </summary>
    private static readonly TimeSpan timeout = TimeSpan.FromSeconds(10);

    public bool IsEnabled => options.Value.Enabled;

    public Task<OperationResult<NetworkSnapshot>> ReadAsync(CancellationToken cancellationToken) =>
        InvokeOperations.InvokeAsync(logger, "Keenetic: read", () => RunAsync(async (shell, token) =>
        {
            var hosts = await shell.ExecuteAsync("show ip hotspot", token);
            var policies = await shell.ExecuteAsync("show ip policy", token);

            try
            {
                return new NetworkSnapshot(KeeneticParser.Hosts(hosts), KeeneticParser.Policies(policies));
            }
            catch (InvalidDataException)
            {
                logger.LogError("Keenetic: an unexpected answer: {Answer}", hosts);
                throw;
            }
        }, cancellationToken));

    public async Task<OperationResult> SetPolicyAsync(string mac, string? policy, CancellationToken cancellationToken) =>
        await InvokeOperations.InvokeAsync(logger, "Keenetic: set the policy", () => RunAsync(async (shell, token) =>
        {
            var host = $"ip hotspot host {string.Join(':', mac.Chunk(2).Select(x => new string(x))).ToLowerInvariant()} policy";
            await shell.ExecuteAsync(policy == null ? $"no {host}" : $"{host} {policy}", token);

            try
            {
                return await shell.ExecuteAsync("system configuration save", token);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException(T($"the policy is changed, but not saved on the router: {e.Message}"), e);
            }
        }, cancellationToken));

    private async Task<T> RunAsync<T>(Func<KeeneticShell, CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);

        try
        {
            using var shell = await KeeneticShell.OpenAsync(options.Value, limit.Token);
            return await action(shell, limit.Token);
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(Texts.T($"no answer in {timeout.TotalSeconds:0} s"), e);
        }
    }
}
