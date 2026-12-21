#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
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
        if(V!=1 || !LibraryItem.Uuid(Device) || Peers is not {Length:1} || !LibraryItem.Uuid(Peers[0])
            || Device==Peers[0] || Account is not {Length:12} || !Account.All(char.IsAsciiHexDigitLower)
            || !active.StartsWith(Account,StringComparison.Ordinal) || Since<=0 || Convert.FromBase64String(Key).Length!=32)
            throw new InvalidDataException("请导入当前百度账号的一对一电脑配对文件。");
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
    internal async Task Transfer(Stream io,Stream file,LibraryItem item,string ticket,bool sending,CancellationToken ct)
    {
        if(item.Bytes is <=0 or >Limit || !LibraryItem.Uuid(ticket))throw new InvalidDataException();
        var buf=new byte[Chunk+40];
        Encoding.ASCII.GetBytes(ticket,buf);
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int seq=0;
        for(long left=item.Bytes;left>0;left-=Chunk)
        {
            ct.ThrowIfCancellationRequested();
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

internal sealed class ArchiveLan(ArchivePair pair, IPAddress address, Func<string> identity,Action<string> report)
{
    private const int Port=38471;
    private readonly ArchiveWire wire=new(Convert.FromBase64String(pair.Key));
    private readonly SemaphoreSlim capacity=new(4);
    private readonly ConcurrentDictionary<string,long> tickets=new();
    private readonly ConcurrentDictionary<string,byte> acknowledged=new();
    private sealed record Endpoint(IPEndPoint Target,long Seen);
    private volatile Endpoint? phone;
    private string Peer=>pair.Peers[0];
    private void Check(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!identity().StartsWith(pair.Account,StringComparison.Ordinal))throw new InvalidOperationException("已切换账号，请重新连接。");
    }
    private static string Field(JsonElement obj,string name)=>obj.GetProperty(name).GetString()??throw new InvalidDataException();
    private async Task Discover(UdpClient udp,int port,CancellationToken ct)
    {
        while(true)
        {
            var packet=await udp.ReceiveAsync(ct);
            if(!ClipWire.IsLan(packet.RemoteEndPoint.Address) || packet.Buffer.Length>2048)continue;
            try
            {
                var info=JsonSerializer.Deserialize<JsonElement>(wire.Open(packet.Buffer));
                int target=info.GetProperty("port").GetInt32();
                if(target is <1024 or >65535 || Field(info,"op")!="hello" || Field(info,"from")!=Peer ||
                    info.GetProperty("stream").GetInt32()<2 || Math.Abs((double)ClipText.Now-info.GetProperty("time").GetInt64())>=120000)continue;
                Check(ct);
                bool fresh=phone==null || ClipText.Now-phone.Seen>=6000;
                phone=new Endpoint(new IPEndPoint(packet.RemoteEndPoint.Address,target),ClipText.Now);
                var reply=wire.Seal(JsonSerializer.SerializeToUtf8Bytes(new {op="hello",stream=2,from=pair.Device,port,time=ClipText.Now}));
                await udp.SendAsync(reply,new IPEndPoint(packet.RemoteEndPoint.Address,Port),ct);
                if(fresh)report("已连接配对手机，可在资料库选择附件直传。");
            }
            catch(Exception) when(!ct.IsCancellationRequested) { /* Ignore unidentified broadcasts. */ }
        }
    }
    private async Task Listen(TcpListener listener,CancellationToken ct)
    {
        while(true)
        {
            var socket=await listener.AcceptTcpClientAsync(ct);
            if(socket.Client.RemoteEndPoint is not IPEndPoint source || phone is not {} endpoint
               || !source.Address.Equals(endpoint.Target.Address) || ClipText.Now-endpoint.Seen>6000 || !capacity.Wait(0))
            {socket.Dispose();continue;}
            _=Serve(socket,ct);
        }
    }
    private async Task Serve(TcpClient socket,CancellationToken ct)
    {
        using(socket)
        using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            try
            {
                socket.NoDelay=true;
                deadline.CancelAfter(TimeSpan.FromSeconds(10));
                await Receive(socket.GetStream(),deadline);
            }
            catch(Exception) when(!ct.IsCancellationRequested){report("附件直传未完成，请核对账号、配对和附件库同步状态。");}
            catch(OperationCanceledException){}
            finally {capacity.Release();}
        }
    }

    internal async Task Receive(Stream io,CancellationTokenSource deadline)
    {
        var ct=deadline.Token;
        Check(ct);
        var j=await wire.ReadJson(io,ct,4*1024*1024);
        var ticket=Field(j,"ticket");
        if(Field(j,"from")!=Peer || Field(j,"to")!=pair.Device || !LibraryItem.Uuid(ticket))throw new InvalidDataException();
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
            bool known=acknowledged.ContainsKey(item.Revision);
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
                        await wire.Transfer(io,file,item,ticket,false,ct);
                    }
                    Check(ct);
                    await receive(item,path,ct);
                    if(acknowledged.Count>8192)acknowledged.Clear();
                    acknowledged.TryAdd(item.Revision,0);
                }
                finally {if(path.Length>0)File.Delete(path);}
            }
            ok=item.Revision;
        }
        Check(ct);
        await wire.WriteJson(io,new {from=pair.Device,ticket,ok},ct);
    }

    internal async Task Send(Stream io,LibraryItem item,Stream file,CancellationToken ct)
    {
        string ticket=LibraryItem.Uuid();
        void Verify(JsonElement msg)
        {
            if(Field(msg,"from")!=Peer || Field(msg,"ticket")!=ticket)throw new InvalidDataException();
        }
        Check(ct);
        await wire.WriteJson(io,new {op="stream",from=pair.Device,to=Peer,ticket,record=item},ct);
        var ready=await wire.ReadJson(io,ct);
        Verify(ready);
        if(ready.GetProperty("need").GetBoolean())await wire.Transfer(io,file,item,ticket,true,ct);
        var ack=await wire.ReadJson(io,ct);
        Verify(ack);
        if(Field(ack,"ok")!=item.Revision)throw new InvalidDataException();
        acknowledged.TryAdd(item.Revision,0);
    }

    private async Task Upload(LibraryItem item,string path,CancellationToken user,CancellationToken session)
    {
        item.Check();
        if(item.Deleted || item.Bytes is <=0 or >ArchiveWire.Limit)throw new InvalidDataException("请选择不超过 100 MiB 的附件。");
        if(phone is not {} peer || ClipText.Now-peer.Seen>=6000)throw new InvalidOperationException("配对手机不在线。");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(session,user);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var ct=deadline.Token;
        Check(ct);
        using var socket=new TcpClient(new IPEndPoint(address,0)){NoDelay=true};
        await socket.ConnectAsync(peer.Target,ct);
        await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
        if(file.Length!=item.Bytes)throw new InvalidDataException();
        // The library creates a new revision when copying from the permanent archive.
        await Send(socket.GetStream(),item,file,ct);
    }
    internal async Task Run(CancellationToken stop)
    {
        pair.Check(identity());
        if(!ClipWire.IsLan(address))throw new InvalidDataException();
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stop);
        var ct=lifetime.Token;
        using var listener=new TcpListener(address,0);
        listener.Start(8);
        using var udp=new UdpClient(new IPEndPoint(IPAddress.Any,Port));
        Task discovery=Discover(udp,((IPEndPoint)listener.LocalEndpoint).Port,ct);
        Task serving=Listen(listener,ct);
        LanAttachments.SendFileAsync=(item,path,user)=>Upload(item,path,user,ct);
        report("附件直传等待已配对手机。请在手机打开剪贴板同步。");
        try
        {
            while(!ct.IsCancellationRequested)
            {
                Check(ct);
                var task=await Task.WhenAny(discovery,serving,Task.Delay(1000,ct));
                if(task==discovery || task==serving)await task;
            }
        }
        finally
        {
            lifetime.Cancel();
            if(!stop.IsCancellationRequested)LanAttachments.SendFileAsync=null;
            try {await Task.WhenAll(discovery,serving);}catch(OperationCanceledException){}
        }
    }
}
