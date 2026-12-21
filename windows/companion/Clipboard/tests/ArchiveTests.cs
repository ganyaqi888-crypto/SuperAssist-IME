using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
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
        int count=0;
        var sender=new ArchiveLan(left,IPAddress.Loopback,()=>identity,_=>{});
        var receiver=new ArchiveLan(right,IPAddress.Loopback,()=>identity,_=>{});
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
            var receive=receiver.Receive(dest.GetStream(),timeout);
            await sender.Send(source.GetStream(),record,new MemoryStream(bytes),deadline.Token);
            await receive;
        }
        Check(count==200);
        var id=LibraryItem.Uuid();
        LanAttachments.ExpireAsync=(ids,_)=>{Check(ids.Single()==id);return Task.CompletedTask;};
        var marker="expired-"+ClipWire.Digest(System.Text.Json.JsonSerializer.Serialize(new[]{id}));
        await wire.WriteJson(source.GetStream(),new{op="expire",expired=new[]{id},from=left.Device,to=right.Device,ticket,marker},deadline.Token);
        await receiver.Receive(dest.GetStream(),deadline);
        Check((await wire.ReadJson(source.GetStream(),deadline.Token)).GetProperty("ok").GetString()==marker);
        LanAttachments.ReceiveFileAsync=null;
        LanAttachments.ExpireAsync=null;
        Console.WriteLine("200 authenticated archive transfers >100 MiB, expiry sync and invalid frame checks passed");
    }
}
