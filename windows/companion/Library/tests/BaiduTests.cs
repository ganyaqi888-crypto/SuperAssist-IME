using System;
using System.Collections.Generic;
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

internal sealed partial class BaiduTests:HttpMessageHandler
{
    private readonly Dictionary<string,byte[]> files=[];
    private readonly List<string> ids=[];
    private readonly Dictionary<string,Dictionary<int,byte[]>> parts=[];
    private int requests,uploads;
    private bool badRedirect,badNode,badDigest,badLogin;
    private long uk=999;
    private string? state;
    static void Assert(bool ok){if(!ok)throw new Exception("Unexpected Baidu result.");}
    static async Task MustReject(Func<Task> action)
    {
        try{await action();}
        catch(InvalidDataException){return;}
        throw new Exception("Expected a failure.");
    }
    internal static async Task Test(string temp)
    {
        using var api=new BaiduTests();
        using var client=new HttpClient(api);
        var ct=CancellationToken.None;
        var access=new BaiduAccess(client);
        api.badLogin=true;
        await MustReject(()=>access.StartAsync(ct));
        api.badLogin=false;
        await access.StartAsync(ct);
        Assert(BaiduAccess.LoginPending);
        await access.LoginAsync("simulated-code-123",ct);
        BaiduAccess.EndLogin();access.Activate();
        Assert(!BaiduAccess.LoginPending&&BaiduAccess.ActiveIdentity.Length==64);
        await MustReject(()=>access.LoginAsync("simulated-code-123",ct));
        api.uk++;
        await MustReject(()=>access.TokenAsync(ct));
        api.uk--;
        var a=new LibraryStore(Path.Combine(temp,"baidu1"),true);
        var b=new LibraryStore(Path.Combine(temp,"baidu2"),true);
        var cloud=new BaiduLibrary(a,access,client);
        var mirror=new BaiduLibrary(b,access,client);
        byte[] file=new byte[(8<<20)+37];new Random(7).NextBytes(file);
        var pdf=await a.ImportAsync(new MemoryStream(file),"演示.pdf","",ct);
        var samples=Enumerable.Range(0,1005).Select(i=>LibraryItem.New("text","话术"+i,"","示例")).ToArray();
        var state=a.Read();
        a.Save(state with {History=[pdf,..samples]});
        api.badNode=true;await MustReject(()=>cloud.SyncAsync(ct));
        api.badNode=false;api.badDigest=true;
        await MustReject(()=>cloud.SyncAsync(ct));api.badDigest=false;
        await cloud.SyncAsync(ct);
        Assert(api.files.Count==1007&&api.uploads==1010);
        api.badRedirect=true;await MustReject(()=>mirror.SyncAsync(ct));api.badRedirect=false;
        await mirror.SyncAsync(ct);
        Assert(b.Read().Heads().Length==1006&&!File.Exists(b.Blob(pdf)));
        await mirror.DownloadAsync(pdf,ct);
        Assert(File.ReadAllBytes(b.Blob(pdf)).SequenceEqual(file));
        var inbox=new LibraryStore(Path.Combine(temp,"inbox"),true);
        await LibraryPanel.MergeInbox(inbox,pdf,b.Blob(pdf),[],ct);
        await LibraryPanel.MergeInbox(inbox,pdf,b.Blob(pdf),[],ct);
        await LibraryPanel.MergeInbox(inbox,samples[0],"",[],ct);
        await LibraryPanel.MergeInbox(inbox,samples[0].Edit("已删除","","",true),"",[],ct);
        Assert(inbox.Read().Heads().Length==1&&await inbox.ValidAsync(pdf,ct));
        await MustReject(()=>LibraryPanel.MergeInbox(inbox,pdf with{Title="名称冲突"},b.Blob(pdf),[],ct));
        await LibraryPanel.MergeInbox(inbox,null,"",[pdf.Id],ct);
        Assert(inbox.Read().Heads().Length==0);
        await MustReject(()=>LibraryPanel.MergeInbox(inbox,pdf,b.Blob(pdf),[],ct));
        await api.CheckHabits(temp,access,cloud);
        await access.LogoutAsync(ct);BaiduAccess.Deactivate();
        await MustReject(()=>access.TokenAsync(ct));
        Console.WriteLine($"PASS mock Baidu {api.requests} requests, {api.files.Count} objects, 3-part upload, pagination, OOB, identity change, redirect, MD5 rejection, LAN replay and expiry.");
    }
    static HttpResponseMessage Json(object o)=>new(HttpStatusCode.OK){Content=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(o))};
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();requests++;
        var url=r.RequestUri!;
        var q=Query.ParseQueryString(url.Query);
        if(url.Host==new Uri(BaiduAccess.Origin).Host)
        {
            Assert(r.Headers.Authorization?.Scheme=="Bearer"&&q.Count==0);
            var op=url.Segments.Last();
            if(op=="start")
            {
                state=url.Segments[^2].TrimEnd('/');
                return Json(new{authorization_url=$"https://openapi.baidu.com/oauth/2.0/authorize?client_id={BaiduAccess.ClientId}&response_type=code&redirect_uri=oob&state="+(badLogin?"bad":state)});
            }
            if(op=="exchange")
            {
                var payload=JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct)).RootElement;
                Assert(payload.GetProperty("state").GetString()==state&&payload.GetProperty("code").GetString()=="simulated-code-123");
            }
            if(op=="revoke")return Json(new{});
            return Json(new{access_token="mock",expires_at=DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds(),renewable=true});
        }
        Assert(url.Host is "pan.baidu.com" or "d.pcs.baidu.com" or "mock.baidupcs.com");
        Assert(q["access_token"]=="mock"&&r.Headers.Authorization==null);
        if(url.AbsolutePath=="/download")
        {
            if(badRedirect)return new(HttpStatusCode.Redirect){Headers={Location=new Uri("https://redirect.invalid/")}};
            return new(HttpStatusCode.OK){Content=new ByteArrayContent(files[ids[int.Parse(q["id"]!)]])};
        }
        switch(q["method"])
        {
            case "uinfo":return Json(new{uk,errno=0,netdisk_name="test"});
            case "list":
                var prefix=q["dir"]+"/";
                return Json(new{errno=0,list=ids.Select((path,fs_id)=>new{path,fs_id,size=files[path].Length,isdir=0})
                    .Where(x=>x.path.StartsWith(prefix,StringComparison.Ordinal)).Skip(int.Parse(q["start"]!)).Take(1000)});
            case "filemetas":
                var i=JsonSerializer.Deserialize<int[]>(q["fsids"]!)![0];
                return Json(new{errno=0,list=new[]{new{path=ids[i],size=files[ids[i]].Length,dlink="https://mock.baidupcs.com/download?id="+i}}});
            case "precreate":
            case "create":
                var body=Query.ParseQueryString(await r.Content!.ReadAsStringAsync(ct));
                var target=body["path"]!;
                Assert(target.StartsWith(BaiduAccess.Root.TrimEnd('/'),StringComparison.Ordinal));
                bool overwrite=target.EndsWith(".json",StringComparison.Ordinal)&&files.ContainsKey(target)&&
                    (target.StartsWith(BaiduAccess.Root+"Habits-v1/")||target.StartsWith(BaiduAccess.Root+"Phrases-v1/"));
                Assert(body["rtype"]==(overwrite?"3":"0"));
                if(body["isdir"]=="1")return Json(new{errno=-8});
                var hashes=JsonSerializer.Deserialize<string[]>(body["block_list"]!)!;
                if(q["method"]=="precreate")
                {
                    parts[target]=[];
                    return Json(new{uploadid="upload",block_list=Enumerable.Range(0,hashes.Length).Reverse()});
                }
                files[target]=parts[target].OrderBy(x=>x.Key).SelectMany(x=>x.Value).ToArray();
                if(!overwrite)ids.Add(target);
                return Json(new{errno=0,path=target,size=files[target].Length});
            case "locateupload":return Json(new{servers=new[]{new{server=badNode?"https://mock.baidupcs.com.invalid":"https://mock.baidupcs.com"}}});
            case "upload":
                uploads++;
                var bytes=await ((MultipartFormDataContent)r.Content!).Single().ReadAsByteArrayAsync(ct);
                parts[q["path"]!].Add(int.Parse(q["partseq"]!),bytes);
                return Json(new{md5=badDigest?"invalid":Convert.ToHexStringLower(MD5.HashData(bytes))});
            default: throw new Exception("Unexpected API");
        }
    }
}
