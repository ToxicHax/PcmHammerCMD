using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;

namespace CMDVersion
{
    public class CMD_PipeServer
    {
        private readonly IPipeCallback pipeCallback;
        private int restartCount = 0;

        public CMD_PipeServer(IPipeCallback pipeCallback)
        {
            this.pipeCallback = pipeCallback;
            StartupPipe();
        }

        private void StartupPipe()
        {
            while (restartCount <= 64)
            {
                using (var pipeServer = new NamedPipeServerStream("cmd_pcmhammer_pipe", PipeDirection.InOut))
                {
                    Log("CMD Pipe server running..");

                    try
                    {
                        HandlePipe(pipeServer);
                    }
                    catch (IOException e) // disconnected or other error
                    {
                        Log("error: " + e.Message);
                    }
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
            writer.WriteLine(message ?? string.Empty);
            writer.Flush();
        }

        private void HandlePipe(NamedPipeServerStream pipeServer)
        {
            using (var reader = new StreamReader(pipeServer))
            using (var writer = new StreamWriter(pipeServer))
            {
                var running = true;
                pipeServer.WaitForConnection();
                writer.WriteLine("server_handshake");
                Log("CMD Client connected, sending handshake");
                writer.Flush();
                while (running)
                {
                    try
                    {
                        pipeServer.WaitForPipeDrain();
                        var message = reader.ReadLine();
                        if (message != null)
                        {
                            if (message != "quit")
                            {
                                // Blocking until we get result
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
                            // Client disconnected (EOF)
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
