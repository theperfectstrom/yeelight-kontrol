using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Tasks;

static class Verify
{
    static int Main()
    {
        var address = LocalBulbDiscovery.Find();
        Console.WriteLine("Discovered: " + address);
        using (var udp = new UdpClient())
        {
            udp.Connect(address, 54321);
            udp.Client.ReceiveTimeout = 3000;
            var packet = Bulb.MakeHello();
            udp.Send(packet, packet.Length);
            var peer = new IPEndPoint(IPAddress.Any, 0);
            var reply = udp.Receive(ref peer);
            if (reply.Length != 32 || !Bulb.ValidHeader(reply))
                throw new IOException("Unexpected miIO handshake");
            Console.WriteLine("miIO handshake verified");
        }

        string tokenPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "YeelightColor5", "token.bin");
        if (!File.Exists(tokenPath))
        {
            Console.WriteLine("No stored token for the new EXE test");
            return 0;
        }
        byte[] token = ProtectedData.Unprotect(File.ReadAllBytes(tokenPath), null, DataProtectionScope.CurrentUser);
        try
        {
            new Bulb().Connect(token);
            Console.WriteLine("Saved token authenticated against discovered Color5");
        }
        finally { Array.Clear(token, 0, token.Length); }
        return 0;
    }
}
