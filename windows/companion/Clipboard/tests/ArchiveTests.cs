using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SuperAssist;

internal static class ArchiveTests
{
    static void Check(bool value){if(!value)throw new InvalidDataException();}
    static async Task Failure<T>(Func<Task> run) where T:Exception
    {
        try {await run();}
        catch(T){return;}
        throw new Exception("expected guard "+typeof(T).Name);
    }

    static async Task DualPhones(ArchivePair pc,string identity,ArchiveWire wire,LibraryItem item,byte[] bytes,CancellationToken ct)
    {
        string a=pc.Peers.Single(), b=LibraryItem.Uuid();
        var config=JsonSerializer.Serialize(new {v=1,device=pc.Device,account=pc.Account,key=pc.Key,since=1,peers=new[]{a,b}});
        var pair=JsonSerializer.Deserialize<ArchivePair>(config,ArchiveWire.Json)!;
        pair.Check(identity);
        await Failure<InvalidDataException>(()=>{(pair with {Key="bad"}).Check(identity);return Task.CompletedTask;});
        await Failure<InvalidDataException>(()=>{pair.Check(pair.Account);return Task.CompletedTask;});
        foreach(string[] invalid in new string[][] {[],[a,a],[a,pc.Device],[a,"invalid"],Enumerable.Range(0,9).Select(_=>LibraryItem.Uuid()).ToArray()})
            await Failure<InvalidDataException>(()=>{(pair with {Peers=invalid}).Check(identity);return Task.CompletedTask;});
        string active=identity;
        var lan=new ArchiveLan(pair,IPAddress.Loopback,()=>active,_=>{});
        var first=IPAddress.Parse("192.168.8.11");
        var second=IPAddress.Parse("192.168.8.12");
        Check(ArchiveLan.DiscoveryPort==38471 && ArchiveLan.TransferPort==38472);
        Check(ArchiveLan.Broadcast(first,IPAddress.Parse("255.255.255.0")).Equals(IPAddress.Parse("192.168.8.255")));
        var hello=JsonSerializer.Deserialize<JsonElement>(wire.Open(lan.Hello()));
        Check(hello.GetProperty("port").GetInt32()==38472 && hello.GetProperty("from").GetString()==pc.Device
            && hello.GetProperty("op").GetString()=="hello" && hello.GetProperty("stream").GetInt32()==2);
        byte[] Packet(string from,int port,int stream=2,long? time=null)=>wire.Seal(JsonSerializer.SerializeToUtf8Bytes(
            new {op="hello",from,port,stream,time=time??ClipText.Now}));
        Check(!lan.AcceptHello(IPAddress.Loopback,Packet(a,12345),ct));
        Check(!lan.AcceptHello(first,Packet(LibraryItem.Uuid(),12345),ct));
        Check(!lan.AcceptHello(first,Packet(a,12345,1),ct));
        Check(!lan.AcceptHello(first,Packet(a,12345,time:ClipText.Now-120001),ct));
        Check(!lan.AcceptHello(first,Packet(a,1023),ct));
        Check(lan.AcceptHello(first,Packet(a,12345),ct));
        await Failure<InvalidDataException>(()=>lan.SendToPeerAsync(LibraryItem.Uuid(),Stream.Null,item,Stream.Null,ct));

        // Discovery is synthetic. The connector can only reach our two ephemeral loopback listeners.
        using var one=new TcpListener(IPAddress.Loopback,0);
        using var two=new TcpListener(IPAddress.Loopback,0);
        one.Start();two.Start();
        int callsA=0,callsB=0,success=0;
        async Task<TcpClient> Connect(IPEndPoint target,CancellationToken token)
        {
            bool isA=target.Equals(new IPEndPoint(first,12345));
            Check(isA || target.Equals(new IPEndPoint(second,23456)));
            if(isA)callsA++;else callsB++;
            var socket=new TcpClient{NoDelay=true};
            await socket.ConnectAsync((IPEndPoint)(isA?one:two).LocalEndpoint,token);
            return socket;
        }
        lan.Delivered+=receipts=>{
            Check(receipts.Select(x=>x.Peer).SequenceEqual(new[]{a,b}));
            Check(receipts.All(x=>x.Revision==item.Revision && x.Hash==item.Hash && x.Time>0));
            success++;
        };
        async Task Respond(TcpListener listener,string id,string fault="")
        {
            using var client=await listener.AcceptTcpClientAsync(ct);
            var io=client.GetStream();
            var j=await wire.ReadJson(io,ct);
            var ticket=j.GetProperty("ticket").GetString()!;
            Check(j.GetProperty("from").GetString()==pair.Device && j.GetProperty("to").GetString()==id);
            Check(j.GetProperty("record").GetProperty("revision").GetString()==item.Revision);
            bool need=fault is not ("missing" or "cached");
            await wire.WriteJson(io,new {from=fault=="ready"?a:id,ticket,need},ct);
            if(fault=="missing")return;
            if(fault=="ready")return;
            if(need)
            {
                using var output=new MemoryStream();
                await wire.Transfer(io,output,item,ticket,false,ct);
                Check(output.ToArray().SequenceEqual(bytes));
            }
            await wire.WriteJson(io,new {from=fault=="peer"?a:id,ticket=fault=="ticket"?LibraryItem.Uuid():ticket,
                ok=fault=="revision"?LibraryItem.Uuid():item.Revision},ct);
        }
        var dir=Directory.CreateTempSubdirectory("SA-ArchiveTest-");
        string path=Path.Combine(dir.FullName,"sample.bin");
        try
        {
            await File.WriteAllBytesAsync(path,bytes,ct);
            Task<ArchiveReceipt[]> Send()=>lan.SendAllAsync(item,path,ct,Connect);
            var only=Respond(one,a);
            await Failure<IOException>(Send);
            await only;
            Check(success==0 && callsA==1 && callsB==0);
            Check(lan.AcceptHello(second,Packet(b,23455),ct));
            Check(lan.AcceptHello(second,Packet(b,23456),ct));
            foreach(string fault in new[]{"ready","peer","ticket","revision","missing",""})
            {
                var replies=Task.WhenAll(Respond(one,a),Respond(two,b,fault));
                if(fault=="")Check((await Send()).Length==2);
                else await Failure<IOException>(Send);
                await replies;
                Check(success==(fault==""?1:0));
            }
            Check(callsA==7 && callsB==6);
            // A previous dual success cannot satisfy a retry missing the second valid ACK.
            var retry=Task.WhenAll(Respond(one,a),Respond(two,b,"ticket"));
            await Failure<IOException>(Send);
            await retry;
            Check(success==1);
            var cached=Task.WhenAll(Respond(one,a,"cached"),Respond(two,b,"cached"));
            Check((await Send()).Length==2);
            await cached;
            Check(success==2);

            int expired=0;
            var original=LanAttachments.ExpireAsync;
            try
            {
                LanAttachments.ExpireAsync=(_,_)=>{expired++;return Task.CompletedTask;};
                async Task Expire(string from,IPAddress address,string to,string ticket)
                {
                    using var io=new MemoryStream();
                    await wire.WriteJson(io,new {op="expire",from,to,ticket,expired=Array.Empty<string>(),marker="expired-"+ClipWire.Digest("[]")},ct);
                    io.Position=0;
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    await lan.Receive(io,timeout,address);
                }
                string ticket=LibraryItem.Uuid();
                await Failure<InvalidDataException>(()=>Expire(b,first,pc.Device,ticket));
                await Failure<InvalidDataException>(()=>Expire(b,second,a,ticket));
                await Failure<InvalidDataException>(()=>Expire(LibraryItem.Uuid(),second,pc.Device,ticket));
                await Expire(b,second,pc.Device,ticket);
                await Failure<InvalidDataException>(()=>Expire(b,second,pc.Device,ticket));
                await Expire(a,first,pc.Device,LibraryItem.Uuid());
                Check(expired==2);
            }
            finally {LanAttachments.ExpireAsync=original;}
            active=new string('f',64);
            await Failure<InvalidOperationException>(()=>lan.SendToPeerAsync(b,Stream.Null,item,Stream.Null,ct));
            await Failure<InvalidDataException>(Send);
            Check(success==2 && callsA==9 && callsB==8);
        }
        finally {File.Delete(path);dir.Delete();}
        Console.WriteLine("Dual peers: discovery, independent routing, partial failure, both ACKs, retry, expiry and account guards passed");
    }

    public static async Task Run(string? fixture)
    {
        var identity=new string('d',64);
        var key=RandomNumberGenerator.GetBytes(32);
        var left=new ArchivePair(1,identity[..12],LibraryItem.Uuid(),[LibraryItem.Uuid()],Convert.ToBase64String(key),1);
        var right=left with{Device=left.Peers.Single(),Peers=[left.Device]};
        left.Check(identity);right.Check(identity);
        await Failure<InvalidDataException>(()=>{left.Check("wrong");return Task.CompletedTask;});
        var wire=new ArchiveWire(key);
        var bytes=new byte[ArchiveWire.Chunk*2+33];
        RandomNumberGenerator.Fill(bytes);
        var item=LibraryItem.New("file","测试文件") with
        {Hash=Convert.ToHexStringLower(SHA256.HashData(bytes)),Bytes=bytes.Length,Filename="example.pdf"};
        var ticket=LibraryItem.Uuid();
        using var tx=new MemoryStream();
        await wire.Transfer(tx,new MemoryStream(bytes),item,ticket,true,default);
        var blocks=tx.ToArray();
        async Task Receive(byte[] data,LibraryItem expected,string id)
        {
            using var dst=new MemoryStream();
            await wire.Transfer(new MemoryStream(data),dst,expected,id,false,default);
            Check(dst.ToArray().SequenceEqual(bytes));
        }
        await Receive(blocks,item,ticket);
        await Failure<InvalidDataException>(()=>Receive(blocks,item,LibraryItem.Uuid()));
        await Failure<InvalidDataException>(()=>Receive(blocks,item with{Hash=new string('0',64)},ticket));
        await Failure<InvalidDataException>(()=>Receive(blocks,item with{Bytes=ArchiveWire.Limit+1},ticket));
        await Failure<EndOfStreamException>(()=>Receive(blocks[..^1],item,ticket));
        var swapped=blocks.ToArray();
        int width=ArchiveWire.Chunk+72;
        Array.Copy(blocks,width,swapped,0,width);
        await Failure<InvalidDataException>(()=>Receive(swapped,item,ticket));
        blocks[^1]^=42;
        await Failure<CryptographicException>(()=>Receive(blocks,item,ticket));
        if(fixture!=null)
        {
            // Cross-check a disposable fixture with the Android provider. No credentials.
            var sample=new ArchiveWire(new byte[32]);
            await using var file=File.Create(fixture);
            await sample.Transfer(file,new MemoryStream(bytes),item,Guid.Empty.ToString(),true,default);
            File.WriteAllText(fixture+".hash",item.Hash);
        }

        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(1));
        await DualPhones(left,identity,wire,item,bytes,deadline.Token);
        int count=0;
        var sender=new ArchiveLan(left,IPAddress.Loopback,()=>identity,_=>{});
        var receiver=new ArchiveLan(right,IPAddress.Loopback,()=>identity,_=>{});
        var simulatedSource=IPAddress.Parse("10.0.0.21");
        LanAttachments.ReceiveFileAsync=async(record,path,ct)=>
        {
            Check((await File.ReadAllBytesAsync(path,ct)).SequenceEqual(bytes));
            Check(record.Hash==item.Hash);
            Interlocked.Increment(ref count);
        };
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var source=new TcpClient{NoDelay=true};
        await source.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var dest=await listener.AcceptTcpClientAsync();
        dest.NoDelay=true;
        for(int i=0;i<200;i++)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            var record=item with{Revision=LibraryItem.Uuid()};
            Check(receiver.AcceptHello(simulatedSource,sender.Hello(),deadline.Token));
            var receive=receiver.Receive(dest.GetStream(),timeout,simulatedSource);
            var receipt=await sender.Send(source.GetStream(),record,new MemoryStream(bytes),deadline.Token);
            Check(receipt.Peer==right.Device && receipt.Revision==record.Revision && receipt.Hash==record.Hash);
            await receive;
        }
        Check(count==200);
        var id=LibraryItem.Uuid();
        LanAttachments.ExpireAsync=(ids,_)=>{Check(ids.Single()==id);return Task.CompletedTask;};
        var marker="expired-"+ClipWire.Digest(System.Text.Json.JsonSerializer.Serialize(new[]{id}));
        await wire.WriteJson(source.GetStream(),new{op="expire",expired=new[]{id},from=left.Device,to=right.Device,ticket,marker},deadline.Token);
        await receiver.Receive(dest.GetStream(),deadline,simulatedSource);
        Check((await wire.ReadJson(source.GetStream(),deadline.Token)).GetProperty("ok").GetString()==marker);
        LanAttachments.ReceiveFileAsync=null;
        LanAttachments.ExpireAsync=null;
        Console.WriteLine("200 authenticated archive transfers >100 MiB, expiry sync and invalid frame checks passed");
    }
}
