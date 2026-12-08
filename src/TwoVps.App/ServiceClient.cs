using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using TwoVps.Core;

namespace TwoVps.App;

/// <summary>Связь окна со службой через локальный канал. Служба видит, кто подключился (уровень Impersonation).</summary>
public static class ServiceClient
{
    public static async Task<IpcResponse> Send(IpcRequest request, int timeoutMs = 15000)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Ipc.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Impersonation);
            using var cts = new CancellationTokenSource(timeoutMs);
            await pipe.ConnectAsync(cts.Token);
            using var w = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            using var r = new StreamReader(pipe, leaveOpen: true);
            await w.WriteLineAsync(JsonSerializer.Serialize(request, Ipc.Json));
            var line = await r.ReadLineAsync(cts.Token);
            return line is null ? new(false, "Служба не ответила.") : JsonSerializer.Deserialize<IpcResponse>(line, Ipc.Json)!;
        }
        catch (OperationCanceledException) { return new(false, "Служба TwoVps не отвечает. Проверьте, что она запущена."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException) { return new(false, "Нет связи со службой TwoVps: " + e.Message); }
    }
}
