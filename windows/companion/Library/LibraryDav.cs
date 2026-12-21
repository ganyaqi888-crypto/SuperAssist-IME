using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace SuperAssist;

// All calls for one store are serialized by the panel. No editing while a transfer is running.
internal sealed class LibraryDav : LibraryCloud
{
    private static readonly HttpClient Shared=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromMinutes(3)};
    protected override string Binding => account.Binding;
    private readonly DavAccount account;
    private readonly HttpClient client;
    private readonly string[] path;
    private readonly AuthenticationHeaderValue auth;

    internal LibraryDav(LibraryStore store,DavAccount account,HttpClient? mock=null) : base(store)
    {
        this.account=DavAccount.Create(account.Url,account.User,account.Password,account.Folder);
        client=mock??Shared;
        path=(account.Folder+"/"+store.Cloud).Split('/',StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString).ToArray();
        auth=new("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(account.User+":"+account.Password)));
    }
    private async Task<HttpResponseMessage> Send(string verb,string suffix,CancellationToken ct,HttpContent? body=null,int depth=-1)
    {
        string prefix=string.Join('/',path.Take(depth<0?path.Length:depth));
        var url=new Uri(account.Url+"/"+prefix+"/"+suffix);
        using var req=new HttpRequestMessage(new HttpMethod(verb),url){Content=body};
        req.Headers.Authorization=auth;
        if(verb=="PROPFIND") req.Headers.Add("Depth","1");
        if(verb=="PUT") req.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        return await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
    }
    internal static async Task<byte[]> ReadBounded(HttpResponseMessage reply,int max,CancellationToken ct)
    {
        reply.EnsureSuccessStatusCode();
        if(reply.Content.Headers.ContentLength>max) throw new InvalidDataException("远端索引超过限制。");
        await using var f=await reply.Content.ReadAsStreamAsync(ct);
        using var m=new MemoryStream();
        byte[] buf=new byte[8192];int n;
        while((n=await f.ReadAsync(buf,ct))!=0)
        {
            if(m.Length+n>max) throw new InvalidDataException("远端索引超过限制。");
            m.Write(buf,0,n);
        }
        return m.ToArray();
    }
    private async Task Setup(CancellationToken ct)
    {
        for(int i=1;i<=path.Length;i++)
        {
            using var reply=await Send("MKCOL","",ct,new ByteArrayContent([]),i);
            if(reply.StatusCode!=HttpStatusCode.MethodNotAllowed)reply.EnsureSuccessStatusCode();
        }
        foreach(var folder in new[]{"records/","objects/"})
        {
            using var reply=await Send("MKCOL",folder,ct,new ByteArrayContent([]));
            if(reply.StatusCode!=HttpStatusCode.MethodNotAllowed)reply.EnsureSuccessStatusCode();
        }
    }
    protected override async Task<HashSet<string>> Listing(bool expired,CancellationToken ct,bool create=true)
    {
        var prop=new StringContent("<d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/></d:prop></d:propfind>",Encoding.UTF8,"application/xml");
        using var reply=await Send("PROPFIND",expired?"expired/":"records/",ct,prop);
        if(reply.StatusCode==HttpStatusCode.NotFound)
        {
            if(expired)return [];
            if(create) {await Setup(ct);return await Listing(false,ct,false);}
        }
        var data=await ReadBounded(reply,8<<20,ct);
        using var reader=XmlReader.Create(new MemoryStream(data),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=8<<20});
        var document=XDocument.Load(reader);
        XNamespace dav="DAV:";
        if(document.Root?.Name!=dav+"multistatus") throw new InvalidDataException("服务未返回 WebDAV 目录。");
        var ids=new HashSet<string>();
        string suffix=expired?".deleted":".json";
        foreach(var entry in document.Root.Elements(dav+"response"))
        {
            var href=entry.Element(dav+"href")?.Value;
            if(href==null||entry.Descendants(dav+"collection").Any())continue;
            var name=Uri.UnescapeDataString(href.Split('/').Last());
            if(name.EndsWith(suffix,StringComparison.Ordinal) && LibraryItem.Uuid(name[..^suffix.Length]))
                ids.Add(name[..^suffix.Length]);
        }
        if(ids.Count>100000)throw new InvalidDataException("云端索引过大。");
        return ids;
    }
    private static string Record(string rev) => LibraryItem.Uuid(rev) ? "records/"+rev+".json" : throw new InvalidDataException();
    protected override async Task<LibraryItem> Fetch(string rev,CancellationToken ct)
    {
        using var reply=await Send("GET",Record(rev),ct);
        var item=JsonSerializer.Deserialize<LibraryItem>(await ReadBounded(reply,256<<10,ct),LibraryStore.Json)??throw new InvalidDataException();
        item.Check();
        if(item.Revision!=rev)throw new InvalidDataException("资料版本不匹配。");
        return item;
    }
    private string ObjectPath(LibraryItem item) => "objects/"+item.ObjectName(store.Archive);
    internal override async Task DownloadAsync(LibraryItem item,CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(10));ct=limit.Token;
        item.Check();
        if(await store.ValidAsync(item,ct))return;
        if(store.Read().Binding!=account.Binding)throw new InvalidDataException("请连接原网盘账号和目录。");
        using var reply=await Send("GET",ObjectPath(item),ct);
        reply.EnsureSuccessStatusCode();
        if(reply.Content.Headers.ContentLength is long n && n!=item.Bytes)throw new InvalidDataException("附件长度不符。");
        await using var stream=await reply.Content.ReadAsStreamAsync(ct);
        await store.AcceptAsync(stream,item,ct);
    }
    protected override async Task UploadBlob(LibraryItem item,CancellationToken ct)
    {
        if(!await store.ValidAsync(item,ct))throw new InvalidDataException("请检查待上传附件的本地副本。");
        string key=ObjectPath(item);
        using var head=await Send("HEAD",key,ct);
        if(head.StatusCode==HttpStatusCode.NotFound)
        {
            using var body=new StreamContent(File.OpenRead(store.Blob(item)));
            body.Headers.ContentType=new MediaTypeHeaderValue("application/octet-stream");
            using var reply=await Send("PUT",key,ct,body);
            if(reply.StatusCode!=HttpStatusCode.PreconditionFailed){reply.EnsureSuccessStatusCode();return;}
        }
        else head.EnsureSuccessStatusCode();
        using var current=await Send("GET",key,ct);
        current.EnsureSuccessStatusCode();
        await using var bytes=await current.Content.ReadAsStreamAsync(ct);
        await store.AcceptAsync(bytes,item,ct);
    }
    protected override async Task PutRecord(LibraryItem item,CancellationToken ct)
    {
        using var body=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(item,LibraryStore.Json));
        body.Headers.ContentType=new MediaTypeHeaderValue("application/json");
        using var put=await Send("PUT",Record(item.Revision),ct,body);
        if(put.StatusCode==HttpStatusCode.PreconditionFailed)Match(item,await Fetch(item.Revision,ct));
        else put.EnsureSuccessStatusCode();
    }
}

internal abstract class LibraryCloud(LibraryStore library)
{
    protected readonly LibraryStore store=library;
    protected abstract string Binding {get;}
    protected abstract Task<HashSet<string>> Listing(bool expired,CancellationToken ct,bool create=true);
    protected abstract Task<LibraryItem> Fetch(string rev,CancellationToken ct);
    protected abstract Task UploadBlob(LibraryItem item,CancellationToken ct);
    protected abstract Task PutRecord(LibraryItem item,CancellationToken ct);
    internal abstract Task DownloadAsync(LibraryItem item,CancellationToken ct);
    internal static void Match(LibraryItem x,LibraryItem y)
    {
        if(x with {Parents=y.Parents}!=y||!x.Parents.SequenceEqual(y.Parents))
            throw new InvalidDataException("版本冲突，已保留本机副本。");
    }
    internal async Task SyncAsync(CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        ct=limit.Token;
        var local=store.Read();
        if(local.Binding!=""&&local.Binding!=Binding)throw new InvalidDataException("本资料已绑定其他账号或目录，请恢复原配置。");
        var remote=await Listing(false,ct);
        var expired=local.Expired.ToHashSet();
        if(store.Archive)expired.UnionWith(await Listing(true,ct));
        var known=local.History.ToDictionary(x=>x.Revision);
        var ack=local.Acknowledged.ToHashSet();
        long length=0;
        foreach(string rev in remote)
        {
            if(ack.Contains(rev))continue;
            var received=await Fetch(rev,ct);
            if(known.TryGetValue(rev,out var saved))Match(saved,received);
            length+=JsonSerializer.SerializeToUtf8Bytes(received,LibraryStore.Json).Length;
            if(length>64<<20||known.Count>=100000)throw new InvalidDataException("本次同步索引过大。");
            known[rev]=received;
            ack.Add(rev);
        }
        ct.ThrowIfCancellationRequested();
        var state=new LibraryIndex(Binding,[..known.Values],[..ack],[..expired]);
        if(local.Binding!=Binding||local.History.Length!=known.Count||local.Acknowledged.Length!=ack.Count||local.Expired.Length!=expired.Count)
            store.Save(state);
        var sent=new HashSet<string>();
        foreach(var item in local.History)
        {
            if(ack.Contains(item.Revision)||expired.Contains(item.Id))continue;
            if(!item.Deleted&&item.Hash!=""&&sent.Add(item.ObjectName(store.Archive)))await UploadBlob(item,ct);
            await PutRecord(item,ct);
            ack.Add(item.Revision);
        }
        if(ack.Count!=state.Acknowledged.Length)store.Save(state with {Acknowledged=[..ack]});
    }
}
