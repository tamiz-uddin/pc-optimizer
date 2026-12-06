using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using PCOptimizer.Core;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Journal;
using PCOptimizer.Core.Security;

namespace PCOptimizer.Broker;

/// <summary>
/// Elevated helper. Security model:
///  - The pipe ACL grants access only to the SID of the user who launched the app
///    (passed with --client-sid) and denies network logons.
///  - Every connection is checked: the client process must be PCOptimizer.App.exe from
///    the parent folder of this broker. This is only meaningful when the install folder
///    is writable by administrators alone (e.g. Program Files) — never ship it elsewhere.
///  - Requests are a fixed enum of operations. The only argument is an opaque ID that the
///    broker resolves against its own fresh enumeration.
///  - Undo data comes only from the broker's own journal in an admin-only folder.
///  - The broker exits after <see cref="IdleTimeout"/> without a connection.
/// </summary>
internal static class Program
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(2);
    private static ChangeJournal? _journal;
    private static string _journalProblem = "";

    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 2 || args[0] != "--client-sid") return 2;

        SecurityIdentifier clientSid;
        try { clientSid = new SecurityIdentifier(args[1]); }
        catch (ArgumentException) { return 2; }

        if (SecureFolder.TryEnsure(AppPaths.MachineData, out string folderError) && SecureFolder.IsAdminOnlyFile(AppPaths.MachineJournal))
        {
            Log.Initialise(AppPaths.MachineLogs);
            _journal = new ChangeJournal(AppPaths.MachineJournal);
        }
        else
        {
            _journalProblem = $"The admin data folder is not secure ({folderError}). Reinstall PC Optimizer to repair it.";
        }
        Log.Info("Broker started.");

        string expectedClient = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "PCOptimizer.App.exe"));

        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(clientSid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));

        while (true)
        {
            // FirstPipeInstance: refuse to start if another process already owns this pipe name.
            using var pipe = NamedPipeServerStreamAcl.Create(
                BrokerProtocol.PipeName(clientSid.Value), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
                BrokerProtocol.MaxResponseBytes, BrokerProtocol.MaxMessageBytes, security);

            using var idle = new CancellationTokenSource(IdleTimeout);
            try { await pipe.WaitForConnectionAsync(idle.Token); }
            catch (OperationCanceledException) { Log.Info("Broker idle, exiting."); return 0; }

            if (!IsTrustedClient(pipe, expectedClient)) { Log.Warn("Rejected an untrusted client."); pipe.Disconnect(); continue; }

            using var requestTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            byte[]? line;
            try { line = await BrokerProtocol.ReadMessageAsync(pipe, requestTimeout.Token); }
            catch (OperationCanceledException) { continue; }

            var request = line is null ? null : BrokerProtocol.DecodeRequest(line);
            BrokerResponse response;
            try
            {
                response = request is null ? new BrokerResponse(false, "Invalid request.") : Handle(request);
            }
            catch (Exception e)
            {
                Log.Error($"Operation {request?.Operation} failed", e);
                response = new BrokerResponse(false, "The admin helper hit an error. Details are in its log.");
            }
            Log.Info($"{request?.Operation.ToString() ?? "invalid"} -> {(response.Ok ? "ok" : "failed")}");

            try { await pipe.WriteAsync(BrokerProtocol.Encode(response)); pipe.WaitForPipeDrain(); }
            catch (IOException) { }

            if (request?.Operation == BrokerOperation.Shutdown) return 0;
        }
    }

    private static bool IsTrustedClient(NamedPipeServerStream pipe, string expectedClient)
    {
        int? pid = PipeClientInfo.GetClientProcessId(pipe.SafePipeHandle);
        if (pid is null) return false;
        try
        {
            using var process = Process.GetProcessById(pid.Value);
            string? path = process.MainModule?.FileName;
            return path is not null && string.Equals(Path.GetFullPath(path), expectedClient, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static BrokerResponse Handle(BrokerRequest r) => r.Operation switch
    {
        BrokerOperation.Ping => new(true, "pong"),
        BrokerOperation.Shutdown => new(true, "Admin helper stopped."),
        BrokerOperation.FlushDns => Operations.FlushDns(),
        BrokerOperation.CleanWindowsTemp => Record(Operations.CleanWindowsTemp()),
        BrokerOperation.CreateRestorePoint => Operations.CreateRestorePoint(),
        BrokerOperation.ListJournal => new(true, _journal is null ? _journalProblem : "ok") { Journal = _journal?.Load().ToList() ?? [] },
        BrokerOperation.UndoJournalEntry => Undo(r.TargetId),
        BrokerOperation.SetStartupItemState => _journal is null ? new(false, _journalProblem) : Operations.SetStartupItem(r.TargetId, r.Enable, _journal),
        BrokerOperation.ReadBootPerformance => Operations.ReadBootPerformance(),
        BrokerOperation.MeasureSystemTargets => Operations.MeasureSystemTargets(),
        BrokerOperation.CleanWindowsUpdateCache => Record(Operations.CleanWindowsUpdate()),
        BrokerOperation.CleanDeliveryOptimisation => Record(Operations.CleanDeliveryOptimisation()),
        BrokerOperation.CleanSystemErrorReports => Record(Operations.CleanErrorReports()),
        BrokerOperation.RemoveWindowsOld => Record(Operations.RemoveWindowsOld()),
        BrokerOperation.ComponentStoreCleanup => Record(Operations.ComponentStoreCleanup()),
        BrokerOperation.ReadMachineHealth => Operations.ReadMachineHealth(),
        _ => new(false, "Unsupported operation."),
    };

    /// <summary>Records cleaning in the history (cleaning can't be undone, but it should be visible).</summary>
    private static BrokerResponse Record(BrokerResponse response)
    {
        if (response.Ok) _journal?.Add(response.Message, UndoKind.None, null, elevated: true);
        return response;
    }

    private static BrokerResponse Undo(string? id)
    {
        if (_journal is null) return new(false, _journalProblem);
        if (id is null || _journal.Find(id) is not { } entry) return new(false, "That change is not in the admin history.");
        var (ok, message) = UndoExecutor.Undo(entry, _journal);
        return new(ok, message);
    }
}
