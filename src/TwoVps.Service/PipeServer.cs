using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using TwoVps.Core;

namespace TwoVps.Service;

/// <summary>
/// Локальный канал для окна. Доступен только пользователям этого компьютера: подключения по сети запрещены правами канала.
/// Команду «Отключить» служба принимает только от пользователя с интерактивным входом.
/// </summary>
public sealed class PipeServer(Controller controller, Log log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var pipe = Create();
            try { await pipe.WaitForConnectionAsync(ct); }
            catch (OperationCanceledException) { await pipe.DisposeAsync(); break; }
            _ = Serve(pipe, ct);
        }
    }

    static NamedPipeServerStream Create()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(Ipc.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, sec);
    }

    async Task Serve(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe;
        try
        {
            var interactive = false;
            pipe.RunAsClient(() => interactive = WindowsIdentity.GetCurrent().Groups?.Any(g => g.Value == "S-1-5-4") == true);
            using var reader = new StreamReader(pipe);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line is null) break;
                IpcResponse resp;
                try
                {
                    var req = JsonSerializer.Deserialize<IpcRequest>(line, Ipc.Json) ?? throw new JsonException("пустой запрос");
                    resp = await controller.Handle(req, interactive);
                }
                catch (JsonException e) { resp = new(false, "Неверный запрос: " + e.Message); }
                await writer.WriteLineAsync(JsonSerializer.Serialize(resp, Ipc.Json));
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException) { }
        catch (Exception e) { log.Write("канал: " + e.Message); }
    }
}
