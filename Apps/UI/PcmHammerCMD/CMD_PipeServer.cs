using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;

namespace CMDVersion
{
    public class CMD_PipeServer
    {
        public const string MainPipeName = "cmd_pcmhammer_pipe";

        private readonly IPipeCallback pipeCallback;
        private readonly CancellationToken shutdownToken;
        private int restartCount = 0;

        public CMD_PipeServer(IPipeCallback pipeCallback, CancellationToken shutdownToken = default)
        {
            this.pipeCallback = pipeCallback;
            this.shutdownToken = shutdownToken;
            StartupPipe();
        }

        private void StartupPipe()
        {
            while (restartCount <= 64 && !shutdownToken.IsCancellationRequested)
            {
                try
                {
                    using (var pipeServer = new NamedPipeServerStream(
                        MainPipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous))
                    {
                        Log("CMD Pipe server running..");
                        HandlePipe(pipeServer);
                    }
                }
                catch (OperationCanceledException)
                {
                    Log("CMD Pipe server shutting down.");
                    return;
                }
                catch (IOException e)
                {
                    if (shutdownToken.IsCancellationRequested)
                    {
                        return;
                    }
                    Log("error: " + e.Message);
                }

                if (shutdownToken.IsCancellationRequested)
                {
                    return;
                }

                restartCount++;
                Thread.Sleep(100);
                if (restartCount > 64)
                {
                    Log("Pipe server has been restarted over 64 times, stopping attempts to restart.");
                    return;
                }
            }
        }

        public void ReturnMessage(string? message, StreamWriter writer)
        {
            CMD_MainNoForm.WritePipeLineSafe(writer, message ?? string.Empty);
        }

        private void HandlePipe(NamedPipeServerStream pipeServer)
        {
            pipeServer.WaitForConnectionAsync(shutdownToken).GetAwaiter().GetResult();

            using (var reader = new StreamReader(pipeServer))
            using (var writer = new StreamWriter(pipeServer))
            {
                var running = true;
                CMD_MainNoForm.WritePipeLineSafe(writer, "server_handshake");
                Log("CMD Client connected, sending handshake");

                while (running && !shutdownToken.IsCancellationRequested)
                {
                    try
                    {
                        pipeServer.WaitForPipeDrain();
                        var message = reader.ReadLine();
                        if (message != null)
                        {
                            if (message != "quit")
                            {
                                var reply = pipeCallback.ProcessPipeMessage(writer, message).GetAwaiter().GetResult();
                                ReturnMessage(reply, writer);
                            }
                            else
                            {
                                running = false;
                            }
                        }
                        else
                        {
                            running = false;
                        }
                    }
                    catch (IOException e)
                    {
                        Log("IOException: " + e.Message);
                        running = false;
                    }
                    catch (OutOfMemoryException e)
                    {
                        Log("OutOfMemoryException: " + e.Message);
                        running = false;
                    }
                }
            }
        }

        private void Log(string v)
        {
            string timestamp = DateTime.Now.ToString("hh:mm:ss:fff");
            Console.WriteLine("[" + timestamp + "]  " + "[CMDPipe] " + v);
        }
    }
}
