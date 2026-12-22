#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace SuperAssist;

// Android ClipboardRelay.kt and WebDavRelayStore.kt. The historical directory name is part of the protocol.
internal sealed record ClipGroup(Guid Id,string Key,string Binding)
{
    public static ClipGroup Parse(string code,DavAccount account)
    {
        code=code.Trim();
        if(!code.StartsWith("cyime://relay?",StringComparison.Ordinal) || code.Length>4096)throw new InvalidDataException();
        var values=code.Split('?')[1].Split('&').Select(x=>x.Split('=',2)).ToDictionary(x=>x[0],x=>Uri.UnescapeDataString(x[1]));
        var key=values["k"].TrimEnd('=');
        if(values["v"]!="1" || !ClipWire.IsSecret(key) || !Guid.TryParseExact(values["g"],"D",out var group) ||
            values.TryGetValue("u",out var url) && url.Length>0 && account.Url.TrimEnd('/')!=url.TrimEnd('/'))
            throw new InvalidDataException();
        return new(group,key,account.Binding);
    }
    public string Code()=>$"cyime://relay?v=1&g={Id}&k={Key}&u=";
    public string BaiduCode()
    {
        if(Binding.Length!=70 || !Binding.StartsWith("baidu-",StringComparison.Ordinal)
            || !Binding[6..].All(char.IsAsciiHexDigitLower) || !ClipWire.IsSecret(Key))
            throw new InvalidDataException();
        return Code()+Binding;
    }
    public override string ToString()=>"加密文字同步组";
    private byte[] Header(Guid device)=>Encoding.UTF8.GetBytes($"CYR1\n{Id}\n{device}");
    private AesGcm Cipher()=>new(Convert.FromBase64String(Key.Replace('-','+').Replace('_','/')+"="),16);
    public byte[] Seal(Guid device,ClipText item)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new {v=1,stamp=item.Stamp,type="text",text=item.Text,hash=item.Hash,size=item.Size,source="SuperAssist-Windows"});
        try
        {
            var frame=new byte[bytes.Length+32];
            "CYR1"u8.CopyTo(frame);
            RandomNumberGenerator.Fill(frame.AsSpan(4,12));
            using var cipher=Cipher();
            cipher.Encrypt(frame.AsSpan(4,12),bytes,frame.AsSpan(16,bytes.Length),frame.AsSpan(bytes.Length+16),Header(device));
            return frame;
        }
        finally {CryptographicOperations.ZeroMemory(bytes);}
    }
    public ClipText? Open(Guid device,ReadOnlySpan<byte> frame)
    {
        if(frame.Length is <32 or >524288 || !frame[..4].SequenceEqual("CYR1"u8))return null;
        byte[] bytes=new byte[frame.Length-32];
        try
        {
            using var cipher=Cipher();
            cipher.Decrypt(frame.Slice(4,12),frame[16..^16],frame[^16..],bytes,Header(device));
            using var doc=JsonDocument.Parse(bytes);
            var j=doc.RootElement;
            if(j.GetProperty("v").GetInt32()!=1 || !j.GetProperty("type").ValueEquals("text"))return null;
            var clip=ClipText.Create(j.GetProperty("text").GetString(),j.GetProperty("stamp").GetInt64());
            return clip is {Stamp:>0,Sensitive:false} && clip.Size==j.GetProperty("size").GetInt32()
                && j.GetProperty("hash").ValueEquals(clip.Hash)?clip:null;
        }
        catch(Exception e) when(e is CryptographicException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {return null;}
        finally {CryptographicOperations.ZeroMemory(bytes);}
    }
}

internal sealed class ClipDav(DavAccount account, ClipGroup group, Guid device, Func<bool> canSend, Func<bool> canReceive,
    Func<ClipText, Func<bool>, Task<bool>> deliver, Action<string> report, HttpMessageHandler? transport=null)
{
    private readonly Channel<bool> wake=Channel.CreateBounded<bool>(1);
    private readonly Dictionary<Guid,string> known=new();
    private ClipText? pending;
    private volatile bool connected, retrying;
    internal bool Connected=>connected;
    internal bool Retrying=>retrying;
    internal bool Sending=>Volatile.Read(ref pending)!=null;
    private long last;

    public void Changed(ClipText? clip)
    {
        Volatile.Write(ref pending,clip);
        wake.Writer.TryWrite(true);
    }
    private async Task Poll(HttpClient http,string folder,CancellationToken ct)
    {
        using var query=new HttpRequestMessage(new HttpMethod("PROPFIND"),folder);
        query.Headers.Add("Depth","1");
        query.Content=new StringContent("<d:propfind xmlns:d=\"DAV:\"><d:prop><d:getetag/></d:prop></d:propfind>",Encoding.UTF8,"application/xml");
        using var list=await http.SendAsync(query,ct);
        list.EnsureSuccessStatusCode();
        using var reader=XmlReader.Create(await list.Content.ReadAsStreamAsync(ct),
            new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=524288});
        XNamespace ns="DAV:";
        var xml=XDocument.Load(reader);
        ClipText? newest=null;
        var updates=new Dictionary<Guid,string>();
        foreach(var row in xml.Descendants(ns+"response").Take(64))
        {
            if(!canReceive() || Volatile.Read(ref pending)!=null)return;
            var name=(row.Element(ns+"href")?.Value??"").Split('/').Last();
            if(!name.EndsWith(".cyr",StringComparison.Ordinal) || !Guid.TryParseExact(name[..^4],"D",out var id) || id==device)continue;
            string? etag=row.Descendants(ns+"getetag").FirstOrDefault()?.Value;
            if(!string.IsNullOrEmpty(etag) && known.TryGetValue(id,out var seen) && seen==etag)continue;
            using var response=await http.GetAsync(folder+id+".cyr",ct);
            if(response.StatusCode==HttpStatusCode.NotFound)continue;
            response.EnsureSuccessStatusCode();
            var clip=group.Open(id,await response.Content.ReadAsByteArrayAsync(ct));
            if(clip!=null && clip.Stamp>last && (newest==null || clip.Stamp>newest.Stamp))newest=clip;
            if(etag!=null)updates[id]=etag;
        }
        if(newest!=null)
        {
            bool Active()=>!ct.IsCancellationRequested && canReceive() && Volatile.Read(ref pending)==null;
            if(!Active())return;
            if(!await deliver(newest,Active))throw new IOException();
            last=newest.Stamp;
            report("已接收网盘加密文字");
        }
        if(known.Count>128)known.Clear();
        foreach(var update in updates)known[update.Key]=update.Value;
    }

    public async Task Run(CancellationToken token)
    {
        if(account.Binding!=group.Binding || new Uri(account.Url).Scheme!="https")throw new InvalidDataException();
        using var http=new HttpClient(transport??new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false});
        http.Timeout=TimeSpan.FromSeconds(12);
        http.MaxResponseContentBufferSize=524288;
        http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(account.User+":"+account.Password)));
        var folder=account.Url.TrimEnd('/')+"/CyIME-Sync/"+group.Id+"/clip/";
        int failures=0;
        bool ready=false;
        // Never replace a local clipboard with an old stored item when the user first enables a group.
        last=ClipText.Now;
        while(!token.IsCancellationRequested)
        {
            try
            {
                if(!ready)
                {
                    string parent=account.Url.TrimEnd('/')+"/";
                    foreach(var part in new[]{"CyIME-Sync",group.Id.ToString(),"clip"})
                    {
                        parent+=part+"/";
                        using var create=new HttpRequestMessage(new HttpMethod("MKCOL"),parent);
                        using var result=await http.SendAsync(create,token);
                        if(result.StatusCode!=HttpStatusCode.MethodNotAllowed)result.EnsureSuccessStatusCode();
                    }
                    ready=true;
                    report("WebDAV 已连接，文字采用端到端加密。");
                }
                var local=Volatile.Read(ref pending);
                if(local!=null && canSend())
                {
                    using var content=new ByteArrayContent(group.Seal(device,local));
                    content.Headers.ContentType=new MediaTypeHeaderValue("application/octet-stream");
                    if(local!=Volatile.Read(ref pending) || !canSend())continue;
                    using var response=await http.PutAsync(folder+device+".cyr",content,token);
                    if(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)ready=false;
                    response.EnsureSuccessStatusCode();
                    last=Math.Max(last,local.Stamp);
                    Interlocked.CompareExchange(ref pending,null,local);
                    report("文字已加密同步到 WebDAV");
                }
                else if(canReceive())await Poll(http,folder,token);
                failures=0;
                connected=true;
                retrying=false;
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){break;}
            catch(Exception e)
            {
                connected=false;
                retrying=true;
                int delay=e is HttpRequestException {StatusCode:HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests}
                    ?180:Math.Min(120,5<<Math.Min(5,failures++));
                report($"WebDAV 暂未连通，{delay} 秒后重试。请检查账号和权限。");
                await Task.Delay(TimeSpan.FromSeconds(delay),token);
                continue;
            }
            using var pause=CancellationTokenSource.CreateLinkedTokenSource(token);
            pause.CancelAfter(TimeSpan.FromSeconds(20));
            try {await wake.Reader.ReadAsync(pause.Token);}
            catch(OperationCanceledException) when(!token.IsCancellationRequested){}
        }
    }
}
