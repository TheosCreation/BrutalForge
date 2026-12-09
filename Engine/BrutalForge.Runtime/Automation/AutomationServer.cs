using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BrutalForge.Runtime.Automation;

/// <summary>
/// The automation transport: a loopback-only TCP listener that takes one JSON command per line and writes one JSON reply
/// per line. Commands are queued for the frame loop (<see cref="AutomationDriver"/>); replies may be written from any thread.
/// </summary>
/// <remarks>Only processes on this machine can connect. Enable it only for recording or testing (see AUTOMATION.md).</remarks>
public sealed class AutomationServer : IDisposable
{
    /// <summary>One connected client: its commands run in order on their own lane.</summary>
    public sealed class Client(TcpClient tcp, int id)
    {
        private readonly object writeLock = new();
        private readonly StreamWriter writer = new(tcp.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

        /// <summary>A number unique to this connection within the server's lifetime.</summary>
        public int Id { get; } = id;

        /// <summary>Whether the connection is still open.</summary>
        public bool Connected => tcp.Connected;

        /// <summary>Writes one reply line; a closed connection drops it.</summary>
        public void Send(string line)
        {
            lock (writeLock)
            {
                try { writer.WriteLine(line); }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }
        }

        internal void Close()
        {
            try { tcp.Close(); }
            catch (ObjectDisposedException) { }
        }
    }

    private readonly TcpListener listener;
    private readonly CancellationTokenSource stopping = new();
    private readonly ConcurrentQueue<(Client Client, string Line)> incoming = new();
    private readonly ConcurrentQueue<Client> closed = new();
    private readonly ConcurrentDictionary<int, Client> clients = new();
    private int nextClient;

    /// <summary>Listens on 127.0.0.1 at <paramref name="port"/> (0 picks a free port; read <see cref="Port"/>).</summary>
    public AutomationServer(int port)
    {
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(Accept);
    }

    /// <summary>The port the server listens on.</summary>
    public int Port
    {
        get;
    }

    /// <summary>Takes the next received command line, in arrival order.</summary>
    public bool TryTake(out Client client, out string line)
    {
        if (incoming.TryDequeue(out var entry))
        {
            client = entry.Client;
            line = entry.Line;
            return true;
        }
        client = null!;
        line = null!;
        return false;
    }

    /// <summary>Takes a client whose connection has closed, so its pending work can be dropped.</summary>
    public bool TryTakeClosed(out Client client) => closed.TryDequeue(out client!);

    private async Task Accept()
    {
        while (!stopping.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await listener.AcceptTcpClientAsync(stopping.Token); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            tcp.NoDelay = true;
            var client = new Client(tcp, Interlocked.Increment(ref nextClient));
            clients[client.Id] = client;
            _ = Task.Run(() => Read(tcp, client));
        }
    }

    private async Task Read(TcpClient tcp, Client client)
    {
        try
        {
            using var reader = new StreamReader(tcp.GetStream(), Encoding.UTF8);
            while (!stopping.IsCancellationRequested && await reader.ReadLineAsync(stopping.Token) is { } line)
                if (line.Length > 0)
                    incoming.Enqueue((client, line));
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (OperationCanceledException) { }
        finally
        {
            clients.TryRemove(client.Id, out _);
            client.Close();
            closed.Enqueue(client);
        }
    }

    /// <summary>Stops listening and closes every connection.</summary>
    public void Dispose()
    {
        stopping.Cancel();
        listener.Stop();
        foreach (var client in clients.Values)
            client.Close();
        clients.Clear();
    }
}
