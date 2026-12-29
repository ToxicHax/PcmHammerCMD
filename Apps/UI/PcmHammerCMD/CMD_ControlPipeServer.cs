using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace CMDVersion
{
    /// <summary>
    /// Out-of-band control pipe (cmd_pcmhammer_control_pipe) that remains responsive
    /// even while a long-running read/write operation is occupying the main pipe.
    /// Supports: ping, cancel, shutdown.
    /// </summary>
    public class CMD_ControlPipeServer : IDisposable
    {
        public const string ControlPipeName = "cmd_pcmhammer_control_pipe";

        private readonly Func<string, string> handleControlCommand;
        private readonly CancellationTokenSource cts = new CancellationTokenSource();
        private Task? listenTask;

        public CMD_ControlPipeServer(Func<string, string> handleControlCommand)
        {
            this.handleControlCommand = handleControlCommand;
        }

        public void Start()
        {
            listenTask = Task.Run(() => ListenLoopAsync(cts.Token));
        }

        private async Task ListenLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using (var pipeServer = new NamedPipeServerStream(
                        ControlPipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous))
                    {
                        await pipeServer.WaitForConnectionAsync(token);

                        using (var reader = new StreamReader(pipeServer))
                        using (var writer = new StreamWriter(pipeServer) { AutoFlush = true })
                        {
                            string? line = await reader.ReadLineAsync();
                            if (!string.IsNullOrWhiteSpace(line))
                            {
                                string reply = handleControlCommand(line!.Trim());
                                await writer.WriteLineAsync(reply);
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (IOException)
                {
                    // Client disconnected early; continue listening.
                }
                catch (Exception)
                {
                    if (!token.IsCancellationRequested)
                    {
                        try { await Task.Delay(200, token); } catch (OperationCanceledException) { break; }
                    }
                }
            }
        }

        public void Stop()
        {
            try { cts.Cancel(); } catch { }
        }

        public void Dispose()
        {
            Stop();
            cts.Dispose();
        }
    }
}
