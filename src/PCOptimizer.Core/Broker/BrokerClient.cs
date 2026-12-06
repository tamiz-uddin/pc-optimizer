using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;

namespace PCOptimizer.Core.Broker;

/// <summary>
/// Used by the (non-elevated) app to run admin-only operations. Starts the broker
/// with a UAC prompt on first use; the broker exits on its own when idle.
/// </summary>
public sealed class BrokerClient(string brokerExePath)
{
    private static readonly string UserSid = WindowsIdentity.GetCurrent().User!.Value;

    public Task<BrokerResponse> SendAsync(BrokerOperation operation, CancellationToken ct = default) =>
        SendAsync(new BrokerRequest(operation), ct);

    public async Task<BrokerResponse> SendAsync(BrokerRequest request, CancellationToken ct = default)
    {
        await using var pipe = new NamedPipeClientStream(".", BrokerProtocol.PipeName(UserSid), PipeDirection.InOut, PipeOptions.Asynchronous);

        if (!await TryConnectAsync(pipe, 300, ct).ConfigureAwait(false))
        {
            if (!StartBroker()) return new BrokerResponse(false, "Administrator permission was declined.");
            if (!await TryConnectAsync(pipe, 15_000, ct).ConfigureAwait(false))
                return new BrokerResponse(false, "The admin helper did not start.");
        }

        await pipe.WriteAsync(BrokerProtocol.Encode(request), ct).ConfigureAwait(false);
        var reply = await BrokerProtocol.ReadMessageAsync(pipe, ct, BrokerProtocol.MaxResponseBytes).ConfigureAwait(false);
        return reply is null
            ? new BrokerResponse(false, "No reply from the admin helper.")
            : BrokerProtocol.DecodeResponse(reply) ?? new BrokerResponse(false, "Malformed reply from the admin helper.");
    }

    private static async Task<bool> TryConnectAsync(NamedPipeClientStream pipe, int timeoutMs, CancellationToken ct)
    {
        try
        {
            await pipe.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException) { return false; }
    }

    private bool StartBroker()
    {
        if (!File.Exists(brokerExePath)) throw new FileNotFoundException("Broker executable not found.", brokerExePath);
        try
        {
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = brokerExePath,
                Arguments = $"--client-sid {UserSid}",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            return true;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) // ERROR_CANCELLED: user said no to UAC
        {
            return false;
        }
    }
}
