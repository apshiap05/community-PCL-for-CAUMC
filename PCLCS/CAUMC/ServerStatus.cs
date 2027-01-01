using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PCLCS.CAUMC;

public sealed class ServerStatus {
    public int Online { get; set; }
    public int Capacity { get; set; }
    public int Latency { get; set; }
    public byte[]? Icon { get; set; }
    private static readonly SemaphoreSlim Slots=new(5);
    private static void WriteInt(Stream stream,int value) {
        var n = unchecked((uint)value);
        do {
            byte part=(byte)(n & 127); n >>= 7;
            stream.WriteByte(n==0 ? part : (byte)(part|128));
        } while(n!=0);
    }
    private static int ReadInt(Stream input) {
        int value=0;
        for(int i=0;i<5;i++) {
            var item=input.ReadByte();
            if(item<0) throw new EndOfStreamException();
            value |= (item&127)<<(7*i);
            if(item<128) return value;
        }
        throw new InvalidDataException();
    }
    public static ServerStatus Decode(byte[] data,int latency) {
        using var packet=new MemoryStream(data);
        if(ReadInt(packet)!=0) throw new InvalidDataException();
        int length=ReadInt(packet);
        if(length<2 || length>262144 || length!=packet.Length-packet.Position) throw new InvalidDataException();
        var status=JObject.Parse(Encoding.UTF8.GetString(data,(int)packet.Position,length));
        var result=new ServerStatus {
            Online=(int?)status["players"]?["online"]??-1,Capacity=(int?)status["players"]?["max"]??-1,Latency=latency
        };
        const string prefix="data:image/png;base64,";
        if (status["favicon"] is JValue icon && icon.Value is string text && text.StartsWith(prefix,StringComparison.Ordinal) && text.Length<90000) {
            try {
                var b=Convert.FromBase64String(text.Substring(prefix.Length));
                if(b.Length>=32 && b[0]==137 && b[1]==80 && b[2]==78 && b[3]==71 &&
                   IPAddress.NetworkToHostOrder(BitConverter.ToInt32(b,16))==64 && IPAddress.NetworkToHostOrder(BitConverter.ToInt32(b,20))==64)
                    result.Icon=b;
            } catch(FormatException) { }
        }
        return result;
    }
    // Use the same DNS service records as Java Edition. Keep the original host in
    // the handshake so proxies can route a shared endpoint to the correct server.
    [StructLayout(LayoutKind.Sequential)]
    private struct DnsRecord {
        public IntPtr Next, Name;
        public ushort Type, Length;
        public uint Flags, Ttl, Reserved;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceData {
        public IntPtr Target;
        public ushort Priority, Weight, Port, Pad;
    }
    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DnsQuery_W(string name, ushort type, uint flags, IntPtr servers, out IntPtr list, IntPtr reserved);
    [DllImport("dnsapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void DnsFree(IntPtr list, int freeType);

    private static (string Host, int Port) ResolveService(string host) {
        const ushort srv = 33;
        var list = IntPtr.Zero;
        var targets = new List<(string Host, ServiceData Record)>();
        try {
            if (DnsQuery_W("_minecraft._tcp." + host + ".", srv, 0, IntPtr.Zero, out list, IntPtr.Zero) == 0) {
                for (var ptr = list; ptr != IntPtr.Zero;) {
                    var record = Marshal.PtrToStructure<DnsRecord>(ptr);
                    if (record.Type == srv && (record.Flags & 3) == 1) {
                        var data = Marshal.PtrToStructure<ServiceData>(IntPtr.Add(ptr, Marshal.SizeOf<DnsRecord>()));
                        var name = ServerCatalog.NormalizeAddress(Marshal.PtrToStringUni(data.Target) ?? "");
                        if (name != "" && !name.Contains(":") && data.Port > 0) targets.Add((name, data));
                    }
                    ptr = record.Next;
                }
            }
        } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) {
            return (host, 25565);
        } finally {
            if (list != IntPtr.Zero) DnsFree(list, 1);
        }
        if (targets.Count == 0) return (host, 25565);
        var priority = targets.Min(t => t.Record.Priority);
        var group = targets.Where(t => t.Record.Priority == priority).ToList();
        int sum = group.Sum(t => (int)t.Record.Weight);
        var random = new Random();
        var selected = random.Next(sum > 0 ? sum : group.Count);
        foreach (var target in group) {
            selected -= sum > 0 ? target.Record.Weight : 1;
            if (selected < 0) return (target.Host, target.Record.Port);
        }
        return (host, 25565);
    }

    public static async Task<ServerStatus?> QueryAsync(string address,CancellationToken token) {
        if(ServerCatalog.NormalizeAddress(address)!=address) return null;
        await Slots.WaitAsync(token).ConfigureAwait(false);
        try {
            string[] parts=address.Split(':'); string host=parts[0];
            int port=parts.Length==2 ? int.Parse(parts[1]) : 25565;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            string destination = host;
            int servicePort = port;
            var deadline = Task.Delay(4000, timeout.Token);
            if (parts.Length == 1 && !IPAddress.TryParse(host, out _)) {
                var service = Task.Run(() => ResolveService(host), timeout.Token);
                if (await Task.WhenAny(service, deadline).ConfigureAwait(false) != service) return null;
                (destination, servicePort) = await service.ConfigureAwait(false);
            }
            var dns=Dns.GetHostAddressesAsync(destination);
            if(await Task.WhenAny(dns,deadline).ConfigureAwait(false)!=dns) return null;
            var publicIps=(await dns.ConfigureAwait(false)).Where(ip=>ip.AddressFamily==AddressFamily.InterNetwork &&
                ServerCatalog.NormalizeAddress(ip.ToString())!="").ToArray();
            if(publicIps.Length==0) return null;
            using var client=new TcpClient {NoDelay=true};
            using var cancel=timeout.Token.Register(client.Close);
            var connection=client.ConnectAsync(publicIps,servicePort);
            if(await Task.WhenAny(connection,deadline).ConfigureAwait(false)!=connection) return null;
            await connection.ConfigureAwait(false);
            using var stream=client.GetStream();
            using var payload=new MemoryStream();
            WriteInt(payload,0); WriteInt(payload,767);
            var name=Encoding.UTF8.GetBytes(host);
            WriteInt(payload,name.Length); payload.Write(name,0,name.Length);
            payload.WriteByte((byte)(port>>8)); payload.WriteByte((byte)port); WriteInt(payload,1);
            using var request=new MemoryStream();
            WriteInt(request,(int)payload.Length); payload.WriteTo(request);
            WriteInt(request,1); WriteInt(request,0);
            var bytes=request.ToArray();
            var watch=Stopwatch.StartNew();
            await stream.WriteAsync(bytes,0,bytes.Length,timeout.Token).ConfigureAwait(false);
            // Read on a worker. Closing the socket also interrupts reads on .NET Framework.
            return await Task.Run(()=>{
                int length=ReadInt(stream);
                if(length<3 || length>262150) return null;
                var response=new byte[length];
                int pos=0;
                while(pos<length) {
                    int count=stream.Read(response,pos,length-pos);
                    if(count==0) throw new EndOfStreamException();
                    pos+=count;
                }
                return Decode(response,Math.Max(1,(int)watch.ElapsedMilliseconds));
            },timeout.Token).ConfigureAwait(false);
        } catch(Exception ex) when(ex is IOException or SocketException or ObjectDisposedException or JsonException or InvalidDataException or
            InvalidOperationException or ArgumentException or TimeoutException or OverflowException or FormatException or OperationCanceledException) {
            return null;
        } finally { Slots.Release(); }
    }
}
