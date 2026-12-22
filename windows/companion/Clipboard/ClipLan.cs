#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace SuperAssist;

// A legacy DavBinding is intentionally ignored. Only a fresh Baidu opt-in enables this transport.
internal sealed record ClipSettings(Guid ServerId, bool Enabled, string Address, string? BaiduBinding,
    bool Send, bool Receive, ClipGrant[] Devices, ClipGroup? Group=null, int Port=48592,bool AutoArchive=false)
{
    public static ClipSettings Off => new(Guid.NewGuid(),false,"",null,true,true,[]);
    public bool Active => Enabled || BaiduBinding != null;
}
internal sealed record ClipRecord(ClipText Clip, bool Imported=false, bool Pinned=false)
{
    public override string ToString()=>Pinned ? "已置顶的文字" : "文字记录";
}

internal sealed class ClipStore(string directory)
{
    private string FileName(string name) => Path.Combine(directory, name);
    private byte[] Read(string name)
    {
        var path = FileName(name);
        if(new FileInfo(path).Length > 131072) throw new InvalidDataException();
        return ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
    }
    private void Write(string name, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        var target = FileName(name);
        var temp = target+"."+Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
            File.Move(temp,target,true);
        }
        finally { File.Delete(temp); }
    }
    internal void SetShots(string identity,bool replace)
    {
        if(identity.Length==0){File.Delete(FileName("shots.dat"));return;}
        if(identity.Length!=64)throw new InvalidDataException();
        Write("shots.dat",System.Text.Encoding.UTF8.GetBytes(identity+(replace?"1":"0")));
    }
    internal bool? Shots(string identity)
    {
        if(identity.Length!=64 || !File.Exists(FileName("shots.dat")))return null;
        var value=System.Text.Encoding.UTF8.GetString(Read("shots.dat"));
        return value==identity+"1"?true:value==identity+"0"?false:null;
    }
    private sealed record HistoryEntry(string Text,DateTimeOffset CopiedAt,bool Pinned);
    private sealed record History(HistoryEntry[] Entries);
    internal ClipText[] HistoryItems()=>ReadHistory().Select(x=>x.Clip).ToArray();
    private byte[] HistoryData()
    {
        var path=FileName("history.dat");
        if(new FileInfo(path).Length>64<<20)throw new InvalidDataException();
        return ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
    }
    internal ClipRecord[] ReadHistory()
    {
        if(!File.Exists(FileName("history.dat")))return [];
        var data=HistoryData();
        try{
            var h=JsonSerializer.Deserialize<History>(data,LibraryStore.Json)??throw new InvalidDataException();
            return h.Entries.OrderByDescending(x=>x.Pinned).ThenByDescending(x=>x.CopiedAt)
                .Select(x=>ClipText.Create(x.Text,x.CopiedAt.ToUnixTimeMilliseconds()) is {} clip
                    ?new ClipRecord(clip,true,x.Pinned):null).OfType<ClipRecord>().ToArray();
        }finally{CryptographicOperations.ZeroMemory(data);}
    }
    // Only explicit removal of a visible imported record can touch this file.
    // Preserve all other entries and any unknown metadata written by the old client.
    internal void RemoveImported(ClipRecord record)
    {
        if(!record.Imported)throw new InvalidOperationException();
        var data=HistoryData();
        try{
            var root=JsonNode.Parse(data,new JsonNodeOptions{PropertyNameCaseInsensitive=true})?.AsObject()
                ??throw new InvalidDataException();
            var rows=root["entries"]?.AsArray()??throw new InvalidDataException();
            for(int i=0;i<rows.Count;i++){
                var row=rows[i].Deserialize<HistoryEntry>(LibraryStore.Json);
                if(row==null || row.Text!=record.Clip.Text || row.Pinned!=record.Pinned ||
                   row.CopiedAt.ToUnixTimeMilliseconds()!=record.Clip.Stamp)continue;
                rows.RemoveAt(i);
                var bytes=JsonSerializer.SerializeToUtf8Bytes(root,LibraryStore.Json);
                try{
                    if(bytes.Length>(64<<20)-4096)throw new InvalidDataException();
                    Write("history.dat",bytes);
                }finally{CryptographicOperations.ZeroMemory(bytes);}
                return;
            }
            throw new InvalidDataException();
        }finally{CryptographicOperations.ZeroMemory(data);}
    }
    public ClipSettings Load() => File.Exists(FileName("settings.dat"))
        ? JsonSerializer.Deserialize<ClipSettings>(Read("settings.dat")) ?? throw new InvalidDataException()
        : ClipSettings.Off;
    public void Save(ClipSettings settings) => Write("settings.dat",JsonSerializer.SerializeToUtf8Bytes(settings));
    public void SavePair(ArchivePair pair) => Write("archive.dat",JsonSerializer.SerializeToUtf8Bytes(pair,ArchiveWire.Json));
    public ArchivePair ReadPair()=>JsonSerializer.Deserialize<ArchivePair>(Read("archive.dat"),ArchiveWire.Json)??throw new InvalidDataException();
    public void ForgetPair()=>File.Delete(FileName("archive.dat"));
    public X509Certificate2 Certificate()
    {
        const string name="identity.dat";
        byte[] bytes;
        if(File.Exists(FileName(name))) bytes=Read(name);
        else
        {
            using var key=RSA.Create(2048);
            var request = new CertificateRequest("CN=SuperAssist IME",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection {new Oid("1.3.6.1.5.5.7.3.1")},false));
            using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10),DateTimeOffset.UtcNow.AddYears(5));
            bytes=cert.Export(X509ContentType.Pfx);
            Write(name,bytes);
        }
        try { return X509CertificateLoader.LoadPkcs12(bytes,null,X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}

internal sealed record ClipPending(Guid PairId, Guid Client, string Name, string Proof, string Code, DateTimeOffset Until);
internal sealed partial class ClipLan(ClipStore store, IPAddress address, int port, Func<ClipText?> outbound,
    Func<ClipText, Func<bool>, Task<bool>> deliver, Action refresh, Action<string> report, bool test=false)
{
    private readonly object gate = new();
    private ClipOffer? offer;
    private ClipPending? pending;
    private bool approved;
    private bool stopped;
    private readonly SemaphoreSlim announceNow=new(0,1);
    private string pin="";
    private ClipSettings settings=ClipSettings.Off;
    public ClipSettings Settings {get {lock(gate)return settings;}}
    public string? Uri {get {lock(gate)return offer!=null && offer.Until>DateTimeOffset.UtcNow ?
        ClipWire.PairingUri(settings.ServerId,pin,address,port,offer) : null;}}
    public ClipPending? Pending {get {lock(gate)return pending!=null && pending.Until>DateTimeOffset.UtcNow ?pending:null;}}
    public void BeginPairing()
    {
        lock(gate)
        {
            if (stopped || pin.Length==0 || !settings.Enabled) return;
            offer=new ClipOffer(Guid.NewGuid(),ClipWire.NewSecret(), DateTimeOffset.UtcNow.AddMinutes(2));
            pending=null; approved=false;
            if(announceNow.CurrentCount==0)announceNow.Release();
        }
    }
    public void CancelPairing() {lock(gate){offer=null;pending=null;approved=false;}}
    public void Approve(ClipPending shown)
    {
        lock(gate)
            if(Pending==shown && !stopped)approved=true;
    }
    public void Update(ClipSettings value)
    {
        lock(gate)
        {
            if(stopped) throw new InvalidOperationException();
            store.Save(value);
            settings=value;
        }
    }
    public void Stop() { lock(gate) { stopped=true; CancelPairing(); } }

    // No application configuration files, logging of requests, or external hosting settings.
    public async Task Run(ClipSettings config, CancellationToken token)
    {
        if(!ClipWire.IsLan(address) && !(test && IPAddress.IsLoopback(address))) throw new ArgumentException();
        using var cert=store.Certificate();
        lock(gate)
        {
            if(stopped || token.IsCancellationRequested)return;
            pin=Convert.ToHexStringLower(SHA256.HashData(cert.RawData));
            settings=config;
        }
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args=[] });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore().UseKestrelHttpsConfiguration()
            .ConfigureKestrel(k =>
            {
                k.AddServerHeader=false;
                k.Limits.MaxConcurrentConnections=32;
                k.Limits.MaxRequestBodySize=ClipText.BodyLimit;
                k.Limits.KeepAliveTimeout=TimeSpan.FromSeconds(35);
                k.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(7);
                k.Listen(address,port,l=>{l.Protocols=HttpProtocols.Http1;l.UseHttps(cert);});
            });
        await using var app=builder.Build();
        app.Run(Handle);
        await app.StartAsync(token);
        report("局域网已连接，可打开配对码添加手机");
        refresh();
        try
        {
            while(!token.IsCancellationRequested)
            {
                if(!test)
                {
                    try { await Announce(token); }
                    catch(SocketException) { /* QR pairing still works on networks that block multicast. */ }
                }
                await announceNow.WaitAsync(Uri!=null ? 3500 : 25000,token);
            }
        }
        finally
        {
            Stop();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await app.StopAsync(timeout.Token);
        }
    }

    private (int,object?) Pair(JsonElement json, bool nearby)
    {
        if(json.GetProperty("v").GetInt32()!=2 || !json.GetProperty("pairing_id").TryGetGuid(out var id)
            || !json.GetProperty("client_id").TryGetGuid(out var client))return (400,null);
        var secret=json.GetProperty("secret").GetString();
        if(!ClipWire.IsSecret(secret))return (400,null);
        var name=new string((json.GetProperty("client_name").GetString()??"手机")
            .Where(x=>char.IsLetterOrDigit(x)||x is ' ' or '-' or '_').Take(48).ToArray());
        lock(gate)
        {
            if (stopped || !settings.Enabled || offer==null || offer.Until<=DateTimeOffset.UtcNow) return (403,null);
            if(nearby)
            {
                var req=new ClipPending(id,client,name,secret!,ClipWire.Code(pin,secret!),offer.Until);
                if(pending==null){pending=req;refresh();}
                if(req!=pending)return (409,null);
                if(!approved)return (202,new {v=2});
            }
            else if(id!=offer.Id || !ClipWire.Same(offer.Secret,secret!))return (403,null);

            var devices=settings.Devices.Where(d=>d.Client!=client).ToList();
            if(devices.Count>=16)return (409,null);
            var key=ClipWire.NewSecret();
            var device=new ClipGrant(Guid.NewGuid(),client,name,ClipWire.Digest(key));
            devices.Add(device);
            Update(settings with{ Devices=devices.ToArray() });
            CancelPairing();
            refresh();
            return (201,new {v=2,device_id=device.Device,server_id=settings.ServerId,server_name="SuperAssist IME",access_token=key});
        }
    }

    private static readonly JsonSerializerOptions Options=new(){Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    private static async Task Respond(HttpContext ctx,int code,object? value=null)
    {
        ctx.Response.StatusCode=code;
        if(value==null)return;
        ctx.Response.ContentType="application/json; charset=utf-8";
        var bytes=JsonSerializer.SerializeToUtf8Bytes(value,Options);
        ctx.Response.ContentLength=bytes.Length;
        await ctx.Response.Body.WriteAsync(bytes,ctx.RequestAborted);
    }

    private async Task Handle(HttpContext ctx)
    {
        ctx.Response.Headers.CacheControl="no-store";
        var req=ctx.Request;
        var ip=ctx.Connection.RemoteIpAddress;
        if(ip==null || (!ClipWire.IsLan(ip) && !(test && IPAddress.IsLoopback(ip)))) {ctx.Response.StatusCode=403;return;}
        if(req.Headers.ContainsKey("Origin")){ctx.Response.StatusCode=403;return;}
        try
        {
            if(req.Method=="POST" && req.Path.Value is "/api/pair" or "/api/pair/nearby")
            {
                if (!req.HasJsonContentType() || req.ContentLength is 0 or >4096){ctx.Response.StatusCode=400;return;}
                var limit=ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
                if(limit is { IsReadOnly:false })limit.MaxRequestBodySize=4096;
                using var body=await JsonDocument.ParseAsync(req.Body,cancellationToken:ctx.RequestAborted);
                var (code,reply)=Pair(body.RootElement,req.Path.Value=="/api/pair/nearby");
                await Respond(ctx,code,reply);
                return;
            }
            var auth=req.Headers.Authorization.ToString();
            if(!auth.StartsWith("Bearer ",StringComparison.Ordinal)|| !ClipWire.IsSecret(auth[7..])){ctx.Response.StatusCode=401;return;}
            var key=ClipWire.Digest(auth[7..]);
            var dev=Settings.Devices.FirstOrDefault(g=>ClipWire.Same(key,g.TokenHash));
            if(dev==null){ctx.Response.StatusCode=401;return;}
            lastContact[dev.Device]=Environment.TickCount64;
            bool Allowed(bool sending)
            {
                lock(gate)return !stopped && !ctx.RequestAborted.IsCancellationRequested && settings.Enabled
                    && (sending?settings.Send:settings.Receive) && settings.Devices.Contains(dev);
            }
            var state=Settings;
            if(req.Method=="GET"&&req.Path=="/api/status")
            {
                var registered=System.Uri.TryCreate(dev.PushOrigin,UriKind.Absolute,out var remote)&&remote.Host==ip.ToString();
                await Respond(ctx,200,new {v=2,connected=true,device_id=dev.Device,push=true,
                    push_pin=registered?dev.PushPin:null,push_port=registered?remote!.Port:0,push_failed=failed.ContainsKey(dev.Device),
                    send_enabled=state.Send,receive_enabled=state.Receive});
                return;
            }
            if(req.Method=="POST" && req.Path=="/api/peer")
            {
                if(!req.HasJsonContentType()||req.ContentLength is null or <=0 or >4096){ctx.Response.StatusCode=400;return;}
                using var doc=await JsonDocument.ParseAsync(req.Body,cancellationToken:ctx.RequestAborted);
                if(!Register(dev,ip,doc.RootElement)){ctx.Response.StatusCode=400;return;}
                refresh();
                await Respond(ctx,200,new {v=2,push=true});
                return;
            }
            if(req.Path!="/api/clipboard"){ctx.Response.StatusCode=404;return;}
            if(!Allowed(req.Method=="GET"))
            {
                await Respond(ctx,403,new {v=2,sync_paused=true,send_enabled=state.Send,receive_enabled=state.Receive});
                return;
            }
            if(req.Method=="GET")
            {
                var current=outbound();
                if(current==null){ctx.Response.StatusCode=204;return;}
                var etag="\""+current.Hash+"\"";
                ctx.Response.Headers.ETag=etag;
                if(req.Headers.IfNoneMatch.ToString()==etag){ctx.Response.StatusCode=304;return;}
                if(!Allowed(true)){ctx.Response.StatusCode=401;return;}
                await Respond(ctx,200,current.Wire);
                return;
            }
            if(req.Method=="PUT" && req.HasJsonContentType())
            {
                using var body=await JsonDocument.ParseAsync(req.Body,cancellationToken:ctx.RequestAborted);
                var incoming=ClipText.Parse(body.RootElement);
                if(incoming==null){ctx.Response.StatusCode=400;return;}
                if(incoming.Sensitive){ctx.Response.StatusCode=403;return;}
                if(!await deliver(incoming,()=>Allowed(false))){ctx.Response.StatusCode=503;return;}
                await Respond(ctx,200,incoming.Wire);
                return;
            }
            ctx.Response.StatusCode=415;
        }
        catch(Exception e) when(e is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {if(!ctx.Response.HasStarted)ctx.Response.StatusCode=400;}
        catch(Exception){if(!ctx.Response.HasStarted)ctx.Response.StatusCode=503;}
    }

    // Unsolicited DNS-SD announcements let Android find the endpoint after an IP change.
    private async Task Announce(CancellationToken ct)
    {
        string id=Settings.ServerId.ToString("N");
        const string service="_cyime-clip._tcp.local";
        string host="sa-"+id+".local",instance="CyIME-"+id+"."+service;
        var bytes=new List<byte>();
        void Number(int v){bytes.Add((byte)(v>>8));bytes.Add((byte)v);}
        void Label(string value){bytes.Add((byte)value.Length);bytes.AddRange(Encoding.ASCII.GetBytes(value));}
        void Name(string value){foreach(var part in value.Split('.')) Label(part);bytes.Add(0);}
        void Record(string name,int type,Action payload)
        {
            Name(name);Number(type);Number(type==12?1:0x8001);Number(0);Number(60);
            var start=bytes.Count;
            Number(0);payload();
            int size=bytes.Count-start-2;
            bytes[start]=(byte)(size>>8);bytes[start+1]=(byte)size;
        }
        Number(0);Number(0x8400);Number(0);Number(4);Number(0);Number(0);
        Record(service,12,()=>Name(instance));
        Record(instance,33,()=>{Number(0);Number(0);Number(port);Name(host);});
        Record(instance,16,()=>{Label("v=2");Label("kind=windows");Label("name=SuperAssist IME");Label("id="+Settings.ServerId);Label("fp="+pin);});
        Record(host,1,()=>bytes.AddRange(address.GetAddressBytes()));
        using var udp=new UdpClient(AddressFamily.InterNetwork);
        udp.Client.ExclusiveAddressUse=false;
        udp.Client.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);
        udp.Client.Bind(new IPEndPoint(address,5353));
        udp.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,address.GetAddressBytes());
        udp.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,255);
        await udp.SendAsync(bytes.ToArray(),new IPEndPoint(IPAddress.Parse("224.0.0.251"),5353),ct);
    }
}
