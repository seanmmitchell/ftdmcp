using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;

namespace FtdMcp.Core;

public interface IBuilder
{
    Reply Send(Request request);
}

public static class Wire
{
    public static string Endpoint => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FtdMcp", "session");

    public static void Write<T>(Stream stream, T value) => Encode(stream,value);

    // Probe chunk sizes without copying the serialized packet to a second buffer.
    public static long PacketSize<T>(T value) => Encode(null,value);

    private static long Encode<T>(Stream? stream,T value)
    {
        using var buffer = new MemoryStream();
        new DataContractJsonSerializer(typeof(T)).WriteObject(buffer, value);
        if (stream!=null)
        {
            stream.Write(BitConverter.GetBytes(checked((int)buffer.Length)), 0, 4);
            buffer.WriteTo(stream);
        }
        return buffer.Length+4;
    }

    public static byte[] ReadExactly(Stream stream, int count)
    {
        if (count is < 1 or > 1048576) throw new InvalidDataException("Invalid bridge packet size.");
        var data = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            var read = stream.Read(data, offset, count - offset);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
        return data;
    }

    public static T Read<T>(Stream stream)
    {
        int length = BitConverter.ToInt32(ReadExactly(stream, 4), 0);
        using var buffer = new MemoryStream(ReadExactly(stream, length), false);
        return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(buffer)!;
    }

    public static byte[] Secret()
    {
        byte[] key = new byte[32];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(key);
        return key;
    }
}

public sealed class LocalClient(string? file = null) : IBuilder
{
    public Reply Send(Request request) => Send(request,default);

    public Reply Send(Request request,CancellationToken token)
    {
        try
        {
            var session = File.ReadAllLines(file ?? Wire.Endpoint);
            if (session.Length != 2 || !int.TryParse(session[0], out int port) || port is < 1 or > 65535 || session[1].Length != 44)
                throw new InvalidDataException("Bad session file.");
            var key = Convert.FromBase64String(session[1]);
            using var client = new TcpClient { ReceiveTimeout = request.Action == "startup" ? 2500 : 32000, SendTimeout = 1500 };
            using var registration=token.Register(client.Dispose);
            client.Connect(IPAddress.Loopback, port);
            using var stream = client.GetStream();
            stream.Write(key, 0, key.Length);
            request.Expires = DateTimeOffset.UtcNow.AddSeconds(2).ToUnixTimeMilliseconds();
            Wire.Write(stream, request);
            var reply = Wire.Read<Reply>(stream) ?? throw new InvalidDataException("Empty bridge reply.");
            if (request.Action is "startup" or "inspect" or "edit_status") reply.BridgeReachable = true;
            return reply;
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SocketException or FormatException or
            System.Runtime.Serialization.SerializationException or UnauthorizedAccessException)
        {
            return Reply.Fail("No reply from the FtD mod. Check the game and inspect before retrying. Use --demo for offline testing.");
        }
    }
}
