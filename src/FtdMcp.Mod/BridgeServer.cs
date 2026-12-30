using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using FtdMcp.Core;

namespace FtdMcp.Mod;

// The socket thread never touches a Unity object. Update() drains requests on the game thread.
public sealed class BridgeServer : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly byte[] secret = Wire.Secret();
    private readonly string path;
    private readonly string session;
    private readonly ConcurrentQueue<(Request request, TaskCompletionSource<Reply> result)> queue = new();
    private volatile bool stopped;
    private int clients;

    public BridgeServer(string? file = null)
    {
        path = file ?? Wire.Endpoint;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        listener.Start(4);
        try
        {
            session = ((IPEndPoint)listener.LocalEndpoint).Port + "\n" + Convert.ToBase64String(secret);
            File.WriteAllText(path, session);
            new Thread(Listen) { IsBackground = true, Name = "FtD MCP loopback" }.Start();
        }
        catch { listener.Stop(); throw; }
    }

    private void Listen()
    {
        while (!stopped)
        {
            try
            {
                var client = listener.AcceptTcpClient();
                if (Interlocked.Increment(ref clients)>8)
                {
                    Interlocked.Decrement(ref clients);
                    client.Dispose();
                    continue;
                }
                ThreadPool.QueueUserWorkItem(_=>Handle(client));
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException
                or System.Runtime.Serialization.SerializationException or ArgumentException or InvalidDataException)
            {
                // Reject malformed, unauthenticated and disconnected peers.
            }
        }
    }

    private void Handle(TcpClient client)
    {
        try
        {
            client.SendTimeout=1000;
            client.ReceiveTimeout=1500;
            using var stream=client.GetStream();
            if (!Wire.ReadExactly(stream,secret.Length).SequenceEqual(secret)) return;
            var request=Wire.Read<Request>(stream);
            if (request==null || request.Expires==0 || stopped) return;
            var result=new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.Enqueue((request,result));
            if (stopped || !result.Task.Wait(30000)) result.TrySetCanceled();
            else Wire.Write(stream,result.Task.Result);
        }
        catch (Exception) { /* A malformed or disconnected peer must not bring down Unity. */ }
        finally { client.Dispose(); Interlocked.Decrement(ref clients); }
    }

    public void Pump(EditSession session)
    {
        if (!queue.TryDequeue(out var work) || work.result.Task.IsCompleted) return;
        try { work.result.TrySetResult(session.Execute(work.request)); }
        catch (Exception e) { work.result.TrySetResult(Reply.Fail("Designer error: " + e.Message)); }
    }

    public void Dispose()
    {
        stopped = true;
        listener.Stop();
        while (queue.TryDequeue(out var work)) work.result.TrySetCanceled();
        try
        {
            if (File.Exists(path) && File.ReadAllText(path) == session) File.Delete(path);
        }
        catch (IOException) { }
    }
}
