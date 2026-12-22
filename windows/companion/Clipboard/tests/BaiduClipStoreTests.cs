using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SuperAssist;
using Query=System.Web.HttpUtility;

// Exercises the production auth, XPan transport and CYR1 envelope without a real account or clipboard.
internal sealed class BaiduClipStoreTests : HttpMessageHandler
{
    private readonly Guid group=Guid.NewGuid(),device=Guid.NewGuid();
    private string Folder=>BaiduAccess.Root+"ClipboardRelay-v1/"+group;
    private string Path=>Folder+"/"+device+".cyr";
    private byte[] staged=[],stored=[];
    private int requests,refreshes,commits;
    private string fault="";
    private readonly TaskCompletionSource uploading=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static string Digest(byte[] value)=>Convert.ToHexStringLower(MD5.HashData(value));
    private static void Check(bool ok)
    {
        if(!ok)throw new Exception("Unexpected mock Baidu clipboard result.");
    }
    private static async Task Reject<T>(Func<Task> call) where T:Exception
    {
        try {await call();}
        catch(T) {return;}
        throw new Exception("Expected rejection of invalid Baidu relay operation.");
    }

    internal static async Task Run()
    {
        using var server=new BaiduClipStoreTests();
        using var client=new HttpClient(server);
        var account=new BaiduAccess(client);
        var ct=CancellationToken.None;
        int changes=0;
        void Notify()=>changes++;
        BaiduAccess.ActiveChanged+=Notify;
        try
        {
            await account.StartAsync(ct);
            await account.LoginAsync("mock-code-only-1234",ct);
            BaiduAccess.EndLogin();
            account.Activate();
            Check(changes==1 && BaiduAccess.ActiveAccount==account && account.Binding=="baidu-"+BaiduAccess.ActiveIdentity);
            var pan=new BaiduClipStore(account,server.group,client);
            var group=new ClipGroup(server.group,ClipWire.NewSecret(),account.Binding);
            var device=server.device;
            var first=await Task.WhenAll(Enumerable.Range(0,16).Select(_=>pan.List(ct)));
            Check(first.All(x=>x.Count==0) && server.refreshes==1);
            int before=server.requests;
            await Reject<InvalidDataException>(()=>pan.Put(device,new byte[32],ct));
            await Reject<InvalidDataException>(()=>pan.Put(device,new byte[524289],ct));
            await Reject<InvalidDataException>(()=>pan.Get(new(device,"",1,524289),ct));
            await Reject<OperationCanceledException>(()=>pan.List(new CancellationToken(true)));
            Check(server.requests==before);
            string previous="";
            for(int i=0;i<1000;i++)
            {
                var clip=ClipText.Create($"合成样本 {i} 📝",ClipText.Now)!;
                var frame=group.Seal(device,clip);
                await pan.Put(device,frame,ct);
                var row=(await pan.List(ct)).Single();
                Check(row==new BaiduClipEntry(device,Digest(frame),42,frame.Length) && row.Version!=previous);
                Check(group.Open(device,await pan.Get(row,ct))==clip);
                previous=row.Version;
            }
            var entry=(await pan.List(ct)).Single();
            await Reject<InvalidDataException>(()=>pan.Get(entry with { Version="mismatch" },ct));
            server.fault="noVersion";
            Check((await pan.List(ct)).Single().Version=="");
            server.fault="maxDevices";
            Check((await pan.List(ct)).Count==64);
            server.fault="tooMany";
            await Reject<InvalidDataException>(()=>pan.List(ct));
            server.fault="duplicate";
            await Reject<InvalidDataException>(()=>pan.List(ct));
            server.fault="wrongFolder";
            await Reject<InvalidDataException>(()=>pan.List(ct));
            server.fault="wrongMeta";
            await Reject<InvalidDataException>(()=>pan.Get(entry,ct));
            server.fault="redirect";
            await Reject<InvalidDataException>(()=>pan.Get(entry,ct));
            server.fault="truncated";
            await Reject<InvalidDataException>(()=>pan.Get(entry,ct));
            var latest=group.Seal(device,ClipText.Create(new string('文',21000),ClipText.Now)!);
            server.fault="badDigest";
            await Reject<InvalidDataException>(()=>pan.Put(device,latest,ct));
            Check(server.commits==1000);
            server.fault="lostAck";
            await Reject<HttpRequestException>(()=>pan.Put(device,latest,ct));
            server.fault="";
            await pan.Put(device,latest,ct);
            Check((await pan.Get((await pan.List(ct)).Single(),ct)).SequenceEqual(latest));

            server.fault="blockUpload";
            var pending=pan.Put(device,latest,ct);
            await server.uploading.Task.WaitAsync(TimeSpan.FromSeconds(3));
            BaiduAccess.Deactivate();
            await Reject<OperationCanceledException>(()=>pending);
            Check(BaiduAccess.ActiveAccount==null && BaiduAccess.ActiveIdentity=="" && changes==2);
            account.Activate();
            before=server.requests;
            await Reject<OperationCanceledException>(()=>pan.List(ct));
            Check(server.requests==before && server.commits==1002 && changes==3);
            Check((await new BaiduClipStore(account,server.group,client).List(ct)).Count==1);
            Console.WriteLine($"PASS Baidu clipboard XPan mock: 1000 encrypted overwrites, {server.requests} requests, renew, bounds, cancel and re-login.");
        }
        finally
        {
            BaiduAccess.ActiveChanged-=Notify;
            BaiduAccess.Deactivate();
            BaiduAccess.EndLogin();
        }
    }

    private static HttpResponseMessage Json(object body)=>new(HttpStatusCode.OK){Content=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body))};
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref requests);
        var url=request.RequestUri!;
        var q=Query.ParseQueryString(url.Query);
        if(url.Host==new Uri(BaiduAccess.Origin).Host)
        {
            Check(request.Headers.Authorization?.Scheme=="Bearer" && q.Count==0);
            var op=url.Segments.Last();
            if(op=="start")return Json(new{authorization_url=$"https://openapi.baidu.com/oauth/2.0/authorize?client_id={BaiduAccess.ClientId}&response_type=code&redirect_uri=oob&state={url.Segments[^2].TrimEnd('/')}"});
            Check(op is "exchange" or "token");
            if(op=="token"){Interlocked.Increment(ref refreshes);await Task.Yield();}
            return Json(new{access_token="mock",renewable=true,expires_at=DateTimeOffset.UtcNow.AddMinutes(op=="token"?60:1).ToUnixTimeMilliseconds()});
        }
        Check(url.Host is "pan.baidu.com" or "d.pcs.baidu.com" or "mock.baidupcs.com");
        Check(q["access_token"]=="mock" && request.Headers.Authorization==null);
        if(url.AbsolutePath=="/download")
        {
            if(fault=="redirect")return new(HttpStatusCode.Redirect){Headers={Location=new Uri("https://example.invalid/")}};
            return new(HttpStatusCode.OK){Content=new ByteArrayContent(fault=="truncated"?stored[..^1]:stored)};
        }
        switch(q["method"])
        {
            case "uinfo":return Json(new{errno=0,uk=123});
            case "list":
                Check(q["dir"]==Folder);
                if(stored.Length==0)return Json(new{errno=-9});
                if(fault is "maxDevices" or "tooMany" or "duplicate")
                    return Json(new{errno=0,list=Enumerable.Range(1,fault=="tooMany"?65:64).Select(i=>
                        new{path=fault=="duplicate"?Path:Folder+"/"+Guid.NewGuid()+".cyr",fs_id=i,size=32})});
                return Json(new{errno=0,list=new object[]{
                    new{path=fault=="wrongFolder"?BaiduAccess.Root+"elsewhere.cyr":Path,fs_id=42,size=stored.Length,md5=fault=="noVersion"?null:Digest(stored).ToUpperInvariant()},
                    new{path=Folder+"/note.txt",fs_id=43,size=128},
                    new{path=Folder+"/"+Guid.NewGuid()+".cyr",fs_id=44,size=524289}
                }});
            case "filemetas":
                Check(q["fsids"]=="[42]");
                return Json(new{list=new[]{new{path=fault=="wrongMeta"?Path+".other":Path,size=stored.Length,dlink="https://mock.baidupcs.com/download"}}});
            case "precreate":
            case "create":
                var body=Query.ParseQueryString(await request.Content!.ReadAsStringAsync(ct));
                if(body["isdir"]=="1")
                {
                    Check(body["rtype"]=="0" && (body["path"]==Folder || body["path"]==BaiduAccess.Root.TrimEnd('/') ||
                        body["path"]==BaiduAccess.Root+"ClipboardRelay-v1"));
                    return Json(new{errno=-8});
                }
                Check(body["path"]==Path && body["rtype"]=="3");
                if(q["method"]=="precreate")return Json(new{uploadid="upload",block_list=new[]{0}});
                Check(JsonSerializer.Deserialize<string[]>(body["block_list"]!)!.Single()==Digest(staged));
                stored=staged;
                commits++;
                if(fault=="lostAck")throw new HttpRequestException();
                return Json(new{path=Path,size=stored.Length});
            case "locateupload":
                Check(q["path"]==Path);
                return Json(new{servers=new[]{new{server="https://mock.baidupcs.com"}}});
            case "upload":
                Check(q["path"]==Path && q["partseq"]=="0");
                staged=await ((MultipartFormDataContent)request.Content!).Single().ReadAsByteArrayAsync(ct);
                Check(staged.AsSpan().StartsWith("CYR1"u8));
                if(fault=="blockUpload"){uploading.TrySetResult();await Task.Delay(TimeSpan.FromSeconds(3),ct);}
                return Json(new{md5=fault=="badDigest"?"invalid":Digest(staged)});
            default:throw new Exception("Unexpected mock API");
        }
    }
}
