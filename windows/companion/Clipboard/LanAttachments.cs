#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SuperAssist;

// Text pairing and the encrypted archive protocol use independent grants.
// Android ClipboardLan requires a trusted, account-bound pair file on each installation.
internal static class LanAttachments
{
    internal static Func<LibraryItem,string,CancellationToken,Task>? SendFileAsync {get;set;}
    internal static Func<LibraryItem,string,CancellationToken,Task>? ReceiveFileAsync {get;set;}
    internal static Func<string[],CancellationToken,Task>? ExpireAsync {get;set;}
}

internal sealed record ArchivePair(int V,string Account,string Device,string[] Peers,string Key,long Since)
{
    internal void Check(string active)
    {
        if(V!=1 || !LibraryItem.Uuid(Device) || Peers is not {Length:>=1 and <=8}
            || Peers.Any(id=>!LibraryItem.Uuid(id)||id==Device) || Peers.Distinct().Count()!=Peers.Length
            || Account is not {Length:12} || !Account.All(char.IsAsciiHexDigitLower)
            || active is not {Length:64} || !active.All(char.IsAsciiHexDigitLower)
            || !active.StartsWith(Account,StringComparison.Ordinal) || Since<=0 || Key==null
            || !Convert.TryFromBase64String(Key,stackalloc byte[32],out var bytes) || bytes!=32)
            throw new InvalidDataException("请导入当前百度账号的有效电脑配对文件。");
    }
}

internal sealed class ArchiveWire(byte[] key)
{
    internal const int Limit=100*1024*1024, Chunk=256*1024;
    private const int Max=4*1024*1024;
    private static readonly byte[] Aad="SuperAssist.LAN.1"u8.ToArray();
    internal static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){PropertyNameCaseInsensitive=false};
    internal byte[] Seal(ReadOnlySpan<byte> data)
    {
        if(data.Length>Max)throw new InvalidDataException();
        var result=new byte[data.Length+28];
        RandomNumberGenerator.Fill(result.AsSpan(0,12));
        using var cipher=new AesGcm(key,16);
        cipher.Encrypt(result.AsSpan(0,12),data,result.AsSpan(12,data.Length),result.AsSpan(data.Length+12),Aad);
        return result;
    }
    internal byte[] Open(ReadOnlySpan<byte> frame)
    {
        if(frame.Length<28 || frame.Length>Max+28)throw new InvalidDataException();
        var result=new byte[frame.Length-28];
        using var cipher=new AesGcm(key,16);
        cipher.Decrypt(frame[..12],frame[12..^16],frame[^16..],result,Aad);
        return result;
    }
    private async Task Write(Stream io,ReadOnlyMemory<byte> data,CancellationToken ct)
    {
        var block=Seal(data.Span);
        var prefix=new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(prefix,block.Length);
        await io.WriteAsync(prefix,ct);
        await io.WriteAsync(block,ct);
    }
    internal Task WriteJson(Stream io,object header,CancellationToken ct) =>
        Write(io,JsonSerializer.SerializeToUtf8Bytes(header,Json),ct);
    private async Task<byte[]> Read(Stream io,int limit,CancellationToken ct)
    {
        var prefix=new byte[4];
        await io.ReadExactlyAsync(prefix,ct);
        var length=BinaryPrimitives.ReadInt32BigEndian(prefix);
        if(length<28 || length>limit+28 || length>Max+28)throw new InvalidDataException();
        var frame=new byte[length];
        await io.ReadExactlyAsync(frame,ct);
        return Open(frame);
    }
    internal async Task<JsonElement> ReadJson(Stream io,CancellationToken ct,int limit=8192) =>
        JsonSerializer.Deserialize<JsonElement>(await Read(io,limit,ct),Json);

    // Android LanChunks uses a 36-byte transfer ID and network-order sequence number on every chunk.
    internal async Task Transfer(Stream io,Stream file,LibraryItem item,string ticket,bool sending,CancellationToken ct,
        Action<CancellationToken>? checkIdentity=null)
    {
        if(item.Bytes is <=0 or >Limit || !LibraryItem.Uuid(ticket))throw new InvalidDataException();
        var buf=new byte[Chunk+40];
        Encoding.ASCII.GetBytes(ticket,buf);
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int seq=0;
        for(long left=item.Bytes;left>0;left-=Chunk)
        {
            ct.ThrowIfCancellationRequested();
            checkIdentity?.Invoke(ct);
            int count=(int)Math.Min(left,Chunk);
            BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(36),seq++);
            if(sending)
            {
                await file.ReadExactlyAsync(buf.AsMemory(40,count),ct);
                digest.AppendData(buf,40,count);
                await Write(io,buf.AsMemory(0,count+40),ct);
            }
            else
            {
                var block=await Read(io,count+40,ct);
                if(block.Length!=count+40 || !block.AsSpan(0,40).SequenceEqual(buf.AsSpan(0,40)))throw new InvalidDataException();
                digest.AppendData(block,40,count);
                await file.WriteAsync(block.AsMemory(40),ct);
            }
        }
        if(Convert.ToHexStringLower(digest.GetHashAndReset())!=item.Hash)throw new InvalidDataException("附件校验失败。");
    }
}

internal sealed record ArchiveReceipt(string Peer,string Revision,string Hash,long Time);

internal sealed class ArchiveLan(ArchivePair pair, IPAddress address, Func<string> identity,Action<string> report)
{
    internal const int DiscoveryPort=38471, TransferPort=38472;
    private readonly ArchiveWire wire=new(Convert.FromBase64String(pair.Key));
    private readonly SemaphoreSlim capacity=new(4);
    private readonly ConcurrentDictionary<string,long> tickets=new();
    // Local imports are independent of outgoing receipts. Never reuse a previous attempt's ACK.
    private readonly ConcurrentDictionary<string,byte> received=new();
    private sealed record Endpoint(IPEndPoint Target,long Seen);
    private readonly ConcurrentDictionary<string,Endpoint> phones=new();
    private readonly string[] peers=pair.Peers.ToArray();
    internal event Action<ArchiveReceipt[]>? Delivered;
    internal int OnlineCount=>phones.Values.Count(Online);
    internal int PeerCount=>peers.Length;
    private static bool Online(Endpoint endpoint)=>Environment.TickCount64-endpoint.Seen<6000;
    private bool Matches(string peer,IPAddress source)=>phones.TryGetValue(peer,out var endpoint)
        && Online(endpoint) && endpoint.Target.Address.Equals(source);
    private void Check(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var active=identity();
        if(active is not {Length:64} || !active.StartsWith(pair.Account,StringComparison.Ordinal))throw new InvalidOperationException("已切换账号，请重新连接。");
    }
    private static string Field(JsonElement obj,string name)=>obj.GetProperty(name).GetString()??throw new InvalidDataException();
    internal byte[] Hello()=>wire.Seal(JsonSerializer.SerializeToUtf8Bytes(
        new {op="hello",stream=2,from=pair.Device,port=TransferPort,time=ClipText.Now}));
    internal static IPAddress Broadcast(IPAddress local,IPAddress mask)
    {
        var bits=mask.GetAddressBytes();
        return new IPAddress(local.GetAddressBytes().Select((b,i)=>(byte)(b|~bits[i])).ToArray());
    }
    internal bool AcceptHello(IPAddress source,byte[] packet,CancellationToken ct)
    {
        if(!ClipWire.IsLan(source) || packet.Length>2048)return false;
        var info=JsonSerializer.Deserialize<JsonElement>(wire.Open(packet));
        int target=info.GetProperty("port").GetInt32();
        var peer=Field(info,"from");
        if(target is <1024 or >65535 || Field(info,"op")!="hello" || !peers.Contains(peer) ||
            info.GetProperty("stream").GetInt32()<2 || Math.Abs((double)ClipText.Now-info.GetProperty("time").GetInt64())>=120000)return false;
        Check(ct);
        bool fresh=!phones.TryGetValue(peer,out var old) || !Online(old);
        phones[peer]=new Endpoint(new IPEndPoint(source,target),Environment.TickCount64);
        if(fresh)report($"已连接 {phones.Values.Count(Online)}/{peers.Length} 台配对手机。");
        return true;
    }
    private async Task Discover(UdpClient udp,CancellationToken ct)
    {
        while(true)
        {
            var packet=await udp.ReceiveAsync(ct);
            try
            {
                var source=packet.RemoteEndPoint.Address;
                if(AcceptHello(source,packet.Buffer,ct))
                    await udp.SendAsync(Hello(),new IPEndPoint(source,DiscoveryPort),ct);
            }
            catch(Exception) when(!ct.IsCancellationRequested) { /* Ignore unidentified broadcasts. */ }
        }
    }
    private async Task Listen(TcpListener listener,CancellationToken ct)
    {
        while(true)
        {
            var socket=await listener.AcceptTcpClientAsync(ct);
            if(socket.Client.RemoteEndPoint is not IPEndPoint source || !peers.Any(id=>Matches(id,source.Address)) || !capacity.Wait(0))
            {socket.Dispose();continue;}
            _=Serve(socket,source.Address,ct);
        }
    }
    private async Task Serve(TcpClient socket,IPAddress source,CancellationToken ct)
    {
        using(socket)
        using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            try
            {
                socket.NoDelay=true;
                deadline.CancelAfter(TimeSpan.FromSeconds(10));
                await Receive(socket.GetStream(),deadline,source);
            }
            catch(Exception) when(!ct.IsCancellationRequested){report("附件直传未完成，请核对账号、配对和附件库同步状态。");}
            catch(OperationCanceledException){}
            finally {capacity.Release();}
        }
    }

    internal async Task Receive(Stream io,CancellationTokenSource deadline,IPAddress source)
    {
        var ct=deadline.Token;
        Check(ct);
        var j=await wire.ReadJson(io,ct,4*1024*1024);
        var ticket=Field(j,"ticket");
        var from=Field(j,"from");
        if(!peers.Contains(from) || !Matches(from,source)
            || Field(j,"to")!=pair.Device || !LibraryItem.Uuid(ticket))throw new InvalidDataException();
        if(tickets.Count>=4096)
            foreach(var e in tickets)if(e.Value<ClipText.Now-600000)tickets.TryRemove(e.Key,out _);
        if(tickets.Count>=4096 || !tickets.TryAdd(ticket,ClipText.Now))throw new InvalidDataException();
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        string ok;
        if(Field(j,"op")=="expire")
        {
            var expired=j.GetProperty("expired").Deserialize<string[]>()??throw new InvalidDataException();
            if(expired.Length>100000 || !expired.All(LibraryItem.Uuid))throw new InvalidDataException();
            ok="expired-"+ClipWire.Digest(JsonSerializer.Serialize(expired));
            if(Field(j,"marker")!=ok)throw new InvalidDataException();
            Check(ct);
            await (LanAttachments.ExpireAsync??throw new InvalidOperationException())(expired,ct);
        }
        else
        {
            if(Field(j,"op")!="stream")throw new InvalidDataException();
            var item=j.GetProperty("record").Deserialize<LibraryItem>(ArchiveWire.Json)??throw new InvalidDataException();
            item.Check();
            if(item.Kind=="category" || item.Bytes>ArchiveWire.Limit)throw new InvalidDataException();
            var receive=LanAttachments.ReceiveFileAsync??throw new InvalidOperationException();
            bool known=received.ContainsKey(item.Revision);
            bool need=!known && !item.Deleted && item.Bytes>0;
            await wire.WriteJson(io,new {from=pair.Device,ticket,need},ct);
            if(!known)
            {
                string path="";
                try
                {
                    if(need)
                    {
                        path=Path.Combine(Path.GetTempPath(),"SA-"+Guid.NewGuid().ToString("N")+".tmp");
                        await using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
                        await wire.Transfer(io,file,item,ticket,false,ct,Check);
                    }
                    Check(ct);
                    await receive(item,path,ct);
                    if(received.Count>8192)received.Clear();
                    received.TryAdd(item.Revision,0);
                }
                finally {if(path.Length>0)File.Delete(path);}
            }
            ok=item.Revision;
        }
        Check(ct);
        await wire.WriteJson(io,new {from=pair.Device,ticket,ok},ct);
    }

    internal Task<ArchiveReceipt> Send(Stream io,LibraryItem item,Stream file,CancellationToken ct)=>
        SendToPeerAsync(peers.Single(),io,item,file,ct);

    internal async Task<ArchiveReceipt> SendToPeerAsync(string peer,Stream io,LibraryItem item,Stream file,CancellationToken ct)
    {
        if(!peers.Contains(peer))throw new InvalidDataException("未配对的手机。");
        item.Check();
        if(item.Kind=="category" || item.Bytes>ArchiveWire.Limit)throw new InvalidDataException();
        string ticket=LibraryItem.Uuid();
        void Verify(JsonElement msg)
        {
            Check(ct);
            if(Field(msg,"from")!=peer || Field(msg,"ticket")!=ticket)throw new InvalidDataException();
        }
        Check(ct);
        await wire.WriteJson(io,new {op="stream",from=pair.Device,to=peer,ticket,record=item},ct);
        var ready=await wire.ReadJson(io,ct);
        Verify(ready);
        if(ready.GetProperty("need").GetBoolean())await wire.Transfer(io,file,item,ticket,true,ct,Check);
        var ack=await wire.ReadJson(io,ct);
        Verify(ack);
        if(Field(ack,"ok")!=item.Revision)throw new InvalidDataException();
        return new ArchiveReceipt(peer,item.Revision,item.Hash,ClipText.Now);
    }

    private async Task<TcpClient> Connect(IPEndPoint endpoint,CancellationToken ct)
    {
        var socket=new TcpClient(new IPEndPoint(address,0)){NoDelay=true};
        try
        {
            await socket.ConnectAsync(endpoint,ct);
            return socket;
        }
        catch {socket.Dispose();throw;}
    }

    internal async Task<ArchiveReceipt[]> SendAllAsync(LibraryItem item,string path,CancellationToken ct,
        Func<IPEndPoint,CancellationToken,Task<TcpClient>>? connect=null)
    {
        pair.Check(identity());
        Check(ct);
        item.Check();
        if(item.Deleted || item.Bytes is <=0 or >ArchiveWire.Limit)throw new InvalidDataException("请选择不超过 100 MiB 的附件。");
        async Task<ArchiveReceipt> Upload(string id)
        {
            if(!phones.TryGetValue(id,out var phone) || !Online(phone))throw new InvalidOperationException("配对手机不在线。");
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            using var socket=await (connect??Connect)(phone.Target,deadline.Token);
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
            if(file.Length!=item.Bytes)throw new InvalidDataException();
            return await SendToPeerAsync(id,socket.GetStream(),item,file,deadline.Token);
        }
        var attempts=peers.Select(Upload).ToArray();
        ArchiveReceipt[] receipts;
        try {receipts=await Task.WhenAll(attempts);}
        catch(Exception ex) when(!ct.IsCancellationRequested)
        {
            var message=$"附件已获 {attempts.Count(t=>t.IsCompletedSuccessfully)}/{peers.Length} 台手机确认，请检查手机连接后重试。";
            report(message);
            throw new IOException(message,ex);
        }
        Check(ct);
        Delivered?.Invoke(receipts);
        report($"附件已送达 {receipts.Length} 台配对手机。");
        return receipts;
    }
    internal async Task Run(CancellationToken stop)
    {
        pair.Check(identity());
        if(!ClipWire.IsLan(address))throw new InvalidDataException();
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stop);
        var ct=lifetime.Token;
        var local=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up)
            .SelectMany(n=>n.GetIPProperties().UnicastAddresses).First(a=>a.Address.Equals(address));
        var broadcast=new IPEndPoint(Broadcast(address,local.IPv4Mask),DiscoveryPort);
        using var listener=new TcpListener(address,TransferPort);
        listener.Start(8);
        using var udp=new UdpClient(new IPEndPoint(IPAddress.Any,DiscoveryPort)){EnableBroadcast=true};
        Task discovery=Discover(udp,ct);
        Task serving=Listen(listener,ct);
        async Task SendFile(LibraryItem item,string path,CancellationToken user)
        {
            using var session=CancellationTokenSource.CreateLinkedTokenSource(ct,user);
            await SendAllAsync(item,path,session.Token);
        }
        LanAttachments.SendFileAsync=SendFile;
        try
        {
            report($"正在等待 {peers.Length} 台配对手机。请在手机打开剪贴板同步。");
            while(!ct.IsCancellationRequested)
            {
                Check(ct);
                try {await udp.SendAsync(Hello(),broadcast,ct);}
                catch(SocketException){/* A direct hello reply can still work when broadcasts are blocked. */}
                var task=await Task.WhenAny(discovery,serving,Task.Delay(1000,ct));
                if(task==discovery || task==serving)await task;
            }
        }
        finally
        {
            lifetime.Cancel();
            if(LanAttachments.SendFileAsync==SendFile)LanAttachments.SendFileAsync=null;
            try {await Task.WhenAll(discovery,serving);}catch(OperationCanceledException){}
        }
    }
}
