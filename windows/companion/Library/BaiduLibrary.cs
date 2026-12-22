using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Entry=SuperAssist.BaiduXPan.Entry;

namespace SuperAssist;

internal sealed partial class BaiduLibrary(LibraryStore library,BaiduAccess account,HttpClient? mock=null) : LibraryCloud(library)
{
    private readonly BaiduXPan pan=new(account,mock);
    private readonly string root=library.Cloud;
    protected override string Binding=>account.Binding;
    private Dictionary<string,Entry> records=[];
    private Dictionary<string,Entry>? objects;
    private Task<Dictionary<string,Entry>> List(string folder,CancellationToken ct,bool habits=false)=>
        pan.List(habits?folder:root+folder,ct,unique:habits);
    private Task<HttpResponseMessage> Download(Entry entry,CancellationToken ct)=>pan.Download(entry,ct);
    private Task Put(string folder,string key,Stream input,CancellationToken ct,bool habits=false,bool replace=false)=>
        pan.Put(habits?folder:root+folder,key,input,ct,replace:habits&&replace);
    protected override async Task<HashSet<string>> Listing(bool expired,CancellationToken ct,bool create=true)
    {
        var list=await List(expired?"expired":"records",ct);
        if(!expired)records=list;
        string ext=expired?".deleted":".json";
        return list.Keys.Where(k=>k.EndsWith(ext,StringComparison.Ordinal)).Select(k=>k[..^ext.Length]).Where(LibraryItem.Uuid).ToHashSet();
    }
    protected override async Task<LibraryItem> Fetch(string rev,CancellationToken ct)
    {
        var entry=records[rev+".json"];
        if(entry.Size is <=0 or >262144)throw new InvalidDataException("单条记录异常。");
        using var response=await Download(entry,ct);
        var bytes=await LibraryDav.ReadBounded(response,(int)entry.Size,ct);
        if(bytes.Length!=entry.Size)throw new InvalidDataException("资料不完整。");
        var item=JsonSerializer.Deserialize<LibraryItem>(bytes,LibraryStore.Json)??throw new InvalidDataException();
        item.Check();
        if(item.Revision!=rev)throw new InvalidDataException("百度资料版本不符。");
        return item;
    }
    private async Task ReadObject(LibraryItem item,Entry entry,CancellationToken ct)
    {
        if(entry.Size!=item.Bytes)throw new InvalidDataException("百度文件大小不符。");
        using var response=await Download(entry,ct);
        await using var stream=await response.Content.ReadAsStreamAsync(ct);
        await store.AcceptAsync(stream,item,ct);
    }
    internal override async Task DownloadAsync(LibraryItem item,CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(10));ct=limit.Token;
        item.Check();
        if(store.Read().Binding!=Binding)throw new InvalidDataException("请恢复原百度账号。");
        objects??=await List("objects",ct);
        if(!objects.TryGetValue(item.ObjectName(store.Archive),out var entry))throw new InvalidDataException("云端暂未找到附件。");
        await ReadObject(item,entry,ct);
    }
    protected override async Task UploadBlob(LibraryItem item,CancellationToken ct)
    {
        objects??=await List("objects",ct);
        string key=item.ObjectName(store.Archive);
        if(objects.TryGetValue(key,out var entry)){await ReadObject(item,entry,ct);return;}
        if(!await store.ValidAsync(item,ct))throw new InvalidDataException("本地缺少附件。");
        await using var input=File.OpenRead(store.Blob(item));
        await Put("objects",key,input,ct);
    }
    protected override async Task PutRecord(LibraryItem item,CancellationToken ct)
    {
        using var input=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(item,LibraryStore.Json));
        await Put("records",item.Revision+".json",input,ct);
    }
}

// Shared XPan transport. The text relay has no local library or attachment store.
internal sealed class BaiduXPan(BaiduAccess account,HttpClient? mock=null)
{
    private const string FileApi="https://pan.baidu.com/rest/2.0/xpan/file";
    private const int Block=4<<20;
    private readonly HttpClient client=mock??BaiduAccess.Http;
    private readonly HashSet<string> folders=[];
    internal void ForgetFolders()=>folders.Clear();
    internal sealed record Entry(long Id,long Size,string Path,string Md5="");
    private static bool Trusted(Uri u)=>u.IsAbsoluteUri&&u.Scheme=="https"&&u.Port==443&&u.UserInfo==""&&u.Fragment==""&&
        (u.Host.EndsWith(".baidu.com",StringComparison.Ordinal)||u.Host.EndsWith(".baidupcs.com",StringComparison.Ordinal));
    private async Task<HttpResponseMessage> Send(Uri uri,CancellationToken ct,HttpContent? body=null)
    {
        if(!Trusted(uri))throw new InvalidDataException("已拒绝不受支持的百度网盘地址。");
        using var req=new HttpRequestMessage(body==null?HttpMethod.Get:HttpMethod.Post,uri){Content=body};
        req.Headers.UserAgent.ParseAdd("pan.baidu.com");
        return await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
    }
    private static int Code(JsonElement j)=>j.TryGetProperty("errno",out var n)||j.TryGetProperty("error_code",out n)?int.Parse(n.ToString(),System.Globalization.CultureInfo.InvariantCulture):0;
    private async Task<JsonElement> Api(string method,CancellationToken ct,Dictionary<string,string>? args=null,
        HttpContent? body=null,int allowed=0,string endpoint=FileApi)
    {
        using var content=body;
        var url=endpoint+"?method="+method+"&access_token="+Uri.EscapeDataString(await account.TokenAsync(ct));
        if(args!=null)foreach(var item in args)url+="&"+item.Key+"="+Uri.EscapeDataString(item.Value);
        using var response=await Send(new Uri(url),ct,body);
        var data=JsonSerializer.Deserialize<JsonElement>(await LibraryDav.ReadBounded(response,8<<20,ct));
        int error=Code(data);
        if(error!=0&&error!=allowed)throw new InvalidDataException(error is 110 or 111 or -6?"百度授权失效，请重新登录。":$"百度网盘错误 {error}，可稍后重试。");
        return data;
    }
    internal async Task<Dictionary<string,Entry>> List(string folder,CancellationToken ct,bool unique=false,bool relay=false)
    {
        string path=BaiduAccess.Root+folder;
        Dictionary<string,Entry> entries=[];
        for(int page=0;page<=100;page++)
        {
            var json=await Api("list",ct,new(){["dir"]=path,["start"]=(page*1000).ToString(),["limit"]="1000",["order"]="name"},allowed:-9);
            if(Code(json)==-9&&page==0)return [];
            var list=json.TryGetProperty("list",out var l)?l:json.GetProperty("data").GetProperty("list");
            if(relay&&list.GetArrayLength()>=1000)throw new InvalidDataException("剪贴板目录过大。");
            foreach(var entry in list.EnumerateArray())
            {
                if(entry.TryGetProperty("isdir",out var kind)&&kind.ToString()=="1")continue;
                var file=entry.GetProperty("path").GetString()??"";
                if(!file.StartsWith(path+"/",StringComparison.Ordinal))throw new InvalidDataException("百度返回了其他目录。");
                var name=file[(path.Length+1)..];
                if(name is "" or "." or ".."||name.Contains('/')||name.Contains('\\')||name.Any(char.IsControl))
                    throw new InvalidDataException("百度文件名异常。");
                if(unique&&entries.ContainsKey(name))throw new InvalidDataException(relay?"剪贴板设备重复。":"学习偏好设备重复。");
                var md5=relay&&entry.TryGetProperty("md5",out var digest)&&digest.ValueKind==JsonValueKind.String?digest.GetString():"";
                entries[name]=new(entry.GetProperty("fs_id").GetInt64(),entry.GetProperty("size").GetInt64(),file,md5??"");
            }
            if(entries.Count>100000)break;
            if(list.GetArrayLength()<1000)return entries;
        }
        throw new InvalidDataException("云端目录超过十万项。");
    }
    internal async Task<HttpResponseMessage> Download(Entry entry,CancellationToken ct)
    {
        var response=await Api("filemetas",ct,new(){["fsids"]="["+entry.Id+"]",["dlink"]="1"},endpoint:"https://pan.baidu.com/rest/2.0/xpan/multimedia");
        var meta=response.GetProperty("list")[0];
        if(Code(meta)!=0||meta.GetProperty("path").GetString()!=entry.Path||meta.GetProperty("size").GetInt64()!=entry.Size)
            throw new InvalidDataException("百度下载元数据不符。");
        var link=new Uri(meta.GetProperty("dlink").GetString()!,UriKind.Absolute);
        if(!Trusted(link))throw new InvalidDataException("百度下载地址不受支持。");
        link=new Uri(link.AbsoluteUri+(link.Query==""?"?":"&")+"access_token="+Uri.EscapeDataString(await account.TokenAsync(ct)));
        for(int i=0;i<6;i++)
        {
            var result=await Send(link,ct);
            if((int)result.StatusCode is >=300 and <400)
            {
                using(result){
                    // Parse the original signed redirect once. The typed Location parser can
                    // decode escaped delimiters inside the CDN URL before validation.
                    if(!result.Headers.NonValidated.TryGetValues("Location",out var locations)||
                        locations.Count!=1||string.IsNullOrWhiteSpace(locations.First())||
                        !Uri.TryCreate(link,locations.First(),out var target)||!Trusted(target))
                        throw new InvalidDataException("百度下载跳转未通过验证。");
                    link=target;
                }
                continue;
            }
            if(!result.IsSuccessStatusCode||result.Content.Headers.ContentLength is long n && n!=entry.Size)
            {
                result.Dispose();throw new InvalidDataException("百度下载失败或大小不符。");
            }
            return result;
        }
        throw new InvalidDataException("百度下载重定向过多。");
    }
    internal async Task Put(string folder,string key,Stream input,CancellationToken ct,bool replace=false)
    {
        var path=BaiduAccess.Root+folder;
        string dir="/apps";
        foreach(string part in path["/apps/".Length..].Split('/'))
        {
            dir+="/"+part;
            if(folders.Contains(dir))continue;
            await Api("create",ct,body:new FormUrlEncodedContent(new Dictionary<string,string>{
                ["path"]=dir,["isdir"]="1",["size"]="0",["rtype"]="0"}),allowed:-8);
            folders.Add(dir);
        }
        path+="/"+key;
        long size=input.Length;
        if(size is <=0 or >LibraryItem.Limit)throw new InvalidDataException("文件为空或过大。");
        var block=new byte[(int)Math.Min(Block,size)];
        List<string> hashes=[];
        async Task<int> ReadPart(int index)
        {
            input.Position=(long)index*Block;
            int length=(int)Math.Min(Block,size-input.Position);
            await input.ReadExactlyAsync(block.AsMemory(0,length),ct);
            return length;
        }
        // XPan requires MD5 on each upload part. Library files independently use SHA-256.
        string PartHash(int n)=>Convert.ToHexStringLower(MD5.HashData(block.AsSpan(0,n)));
        while(input.Position<size)hashes.Add(PartHash(await ReadPart(hashes.Count)));
        var fields=new Dictionary<string,string>{["path"]=path,["size"]=size.ToString(),["isdir"]="0",["rtype"]=replace?"3":"0",["block_list"]=JsonSerializer.Serialize(hashes)};
        var pre=await Api("precreate",ct,body:new FormUrlEncodedContent(new Dictionary<string,string>(fields){["autoinit"]="1"}));
        string id=pre.GetProperty("uploadid").GetString()??throw new InvalidDataException();
        var loc=await Api("locateupload",ct,new(){["appid"]="250528",["path"]=path,["uploadid"]=id,["upload_version"]="2.0"},
            endpoint:"https://d.pcs.baidu.com/rest/2.0/pcs/file");
        var host=loc.GetProperty("servers").EnumerateArray().Select(x=>x.GetProperty("server").GetString())
            .Select(s=>Uri.TryCreate(s,UriKind.Absolute,out var u)?u:null).FirstOrDefault(u=>u!=null&&Trusted(u))
            ??throw new InvalidDataException("百度未返回可信上传节点。");
        var indexes=pre.TryGetProperty("block_list",out var list)&&list.GetArrayLength()>0?
            list.EnumerateArray().Select(x=>int.Parse(x.ToString(),System.Globalization.CultureInfo.InvariantCulture)).ToArray():new[]{0};
        if(indexes.Length>hashes.Count||indexes.Distinct().Count()!=indexes.Length)throw new InvalidDataException("分片数量异常。");
        foreach(int i in indexes)
        {
            if(i<0||i>=hashes.Count)throw new InvalidDataException("上传分片编号越界。");
            int n=await ReadPart(i);
            if(PartHash(n)!=hashes[i])throw new InvalidDataException("上传文件有变动。");
            var body=new MultipartFormDataContent();
            var bytes=new ByteArrayContent(block,0,n);
            bytes.Headers.ContentType=new MediaTypeHeaderValue("application/octet-stream");
            body.Add(bytes,"file","part");
            var result=await Api("upload",ct,new(){["type"]="tmpfile",["path"]=path,["uploadid"]=id,["partseq"]=i.ToString()},body,
                endpoint:host.GetLeftPart(UriPartial.Authority)+"/rest/2.0/pcs/superfile2");
            if(!hashes[i].Equals(result.GetProperty("md5").GetString(),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("百度上传分片校验失败。");
        }
        fields["uploadid"]=id;
        var created=await Api("create",ct,body:new FormUrlEncodedContent(fields));
        if(created.GetProperty("path").GetString()!=path||created.GetProperty("size").GetInt64()!=size)
            throw new InvalidDataException("百度上传返回文件不符。");
    }
}
