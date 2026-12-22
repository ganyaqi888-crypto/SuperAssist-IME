using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SuperAssist;

static void Check(bool value, string name)
{
    if (!value)throw new Exception(name);
}

// Report a failed check to the runner, without a Windows unhandled-exception dialog.
try
{
    await BaiduClipStoreTests.Run();
    await BaiduClipRelayTests.Run();
    var cloudOnly=ClipSettings.Off with{BaiduBinding="test",AutoArchive=true};
    Check(ClipboardPanel.CaptureScope(cloudOnly,true,false,false)==(true,true,false),"Baidu text never grants attachments");
    if(args is ["--baidu-only"])return;
    var guard = new ClipOrder();
    var off=ClipSettings.Off;
    var enabled=off with{Enabled=true,AutoArchive=true};
    Check(ClipboardPanel.CaptureScope(off,false,false,false)==(false,false,false),"no implicit capture");
    Check(ClipboardPanel.CaptureScope(enabled,false,true,false)==(true,false,false),"session-only cannot share or read files");
    Check(ClipboardPanel.CaptureScope(enabled with{Send=false},true,false,false)==(false,false,false),"receive-only");
    Check(ClipboardPanel.CaptureScope(enabled with{Send=false},true,true,false)==(true,false,false),"local opt-in and receive-only");
    Check(ClipboardPanel.CaptureScope(enabled,true,true,true)==(false,false,false),"ignore login");
    Check(ClipboardPanel.CaptureScope(enabled,true,false,false)==(true,true,true),"preserve existing grant");
    Check(ClipboardPanel.CaptureScope(enabled with{AutoArchive=false},true,false,false)==(true,true,false),"attachments separate");
    var first = guard.Local("测试订单：12 USD")!;
    Check(guard.Local(first.Text)==null,"duplicate local");
    Check(guard.Accept(ClipText.Create("old", first.Stamp-1)!, _=>throw new Exception("stale")),"old");
    Check(ClipText.Create(new string('a',65537),0)==null && ClipText.Create(new string('你',22000),0)==null,"limit");
    Check(ClipText.Create("token=demo",0)!.Sensitive && ClipText.Create("000011",0)!.Sensitive,"skip sensitive");
    Check(!guard.Accept(ClipText.Create("next",first.Stamp+1)!,_=>false),"busy");
    var writes=0;
    for(int i=1;i<=10000;i++)
    {
        var item=ClipText.Create($"工作室 · 简介 {i} 🚛", first.Stamp+i)!;
        Check(guard.Accept(item,_=>{writes++;return true;}),"accept");
        Check(guard.Accept(item,_=>throw new Exception("repeated")),"idempotent");
        Check(guard.Local(item.Text)==null,"no echo");
    }
    Check(writes==10000,"clock");
    Console.WriteLine("10000 clock + duplicate + no echo cycles passed");
    await ArchiveTests.Run(args.Length==1?args[0]+".bin":null);
    var folder=Directory.CreateTempSubdirectory("ClipTest-");
    try
    {
        var store=new ClipStore(folder.FullName);
        var data=JsonSerializer.SerializeToUtf8Bytes(new{Version=3,Entries=Enumerable.Range(1,823)
            .Select(i=>new{Text=$"历史 {i}",CopiedAt=DateTimeOffset.UtcNow.AddSeconds(-i),Pinned=i==700,Extra=i})});
        File.WriteAllBytes(Path.Combine(folder.FullName,"history.dat"),ProtectedData.Protect(data,null,DataProtectionScope.CurrentUser));
        var prior=store.HistoryItems();
        Check(prior.Length==823 && prior[0].Text=="历史 700","encrypted history and pinned priority");
        var records=store.ReadHistory();
        var recent=new ClipRecord(ClipText.Create("Today",ClipText.Now)!);
        var rows=ClipboardPanel.FilterRows([recent,new(records[0].Clip)],records,"");
        Check(rows.Length==824 && rows[0].Pinned && rows[0].Imported && rows[1]==recent,"all records, pin, deduplicate");
        Check(ClipboardPanel.FilterRows([recent],records,"today").Single()==recent,"case-insensitive filter");
        Check(ClipboardPanel.FilterRows([],records,"历史 823").Single().Clip==prior[^1],"search beyond first hundred");
        try{store.RemoveImported(recent);throw new Exception("session deletion crossed scopes");}
        catch(InvalidOperationException){}
        store.RemoveImported(records[^1]);
        var after=store.ReadHistory();
        Check(after.Length==822 && after[0].Pinned && !after.Contains(records[^1]),"selective encrypted removal");
        var updated=ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(folder.FullName,"history.dat")),null,DataProtectionScope.CurrentUser);
        using(var preserved=JsonDocument.Parse(updated)){
            var root=preserved.RootElement;
            Check(root.GetProperty("Version").GetInt32()==3 && root.GetProperty("Entries")[0].GetProperty("Extra").GetInt32()==1,"preserve unknown metadata");
        }
        Console.WriteLine("Encrypted history reload passed");
        var shotAccount=new string('a',64);
        foreach(var overwrite in new[]{false,true}){
            store.SetShots(shotAccount,overwrite);
            Check(new ClipStore(folder.FullName).Shots(shotAccount)==overwrite,"shots restart");
            Check(store.Shots(new string('b',64))==null,"shots shotAccount guard");
        }
        store.SetShots("",false);
        Check(store.Shots(shotAccount)==null,"shots revoke");
        for(uint n=1;n<=100000;n++){
            Check(!PhoneClipboardWriter.CanReplace(n,n+1,n,true,true,true),"sequence guard");
            Check(!PhoneClipboardWriter.CanReplace(n,n,0,false,false),"default guard");
            Check(PhoneClipboardWriter.CanReplace(n,n,0,false,false,true),"explicit replace");
        }
        Console.WriteLine("100000 screenshot sequence cycles + restart and shotAccount guards passed");
        var settings=ClipSettings.Off with {Enabled=true};
        store.Save(settings);
        using var cert=store.Certificate();
        var pin=Convert.ToHexStringLower(SHA256.HashData(cert.RawData));
        using var cert2=store.Certificate();
        Check(cert.RawData.SequenceEqual(cert2.RawData),"identity roundtrip");
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var port=((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var cancel=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var snapshot=ClipText.Create("合成测试 🚚",ClipText.Now)!;
        var rx=0;
        var lan=new ClipLan(store,IPAddress.Loopback,port,()=>snapshot,(text,active)=>
        {
            Check(text.Hash==snapshot.Hash && active(),"delivery");
            Interlocked.Increment(ref rx);
            return Task.FromResult(true);
        },()=>ready.TrySetResult(),Console.WriteLine,true);
        var runner=lan.Run(settings,cancel.Token);
        if(await Task.WhenAny(runner,ready.Task,Task.Delay(8000))!=ready.Task)
        {
            cancel.Cancel();
            await runner;
            throw new Exception("launch failed");
        }
        using var client=new HttpClient(new HttpClientHandler
        {
            UseProxy=false,
            ServerCertificateCustomValidationCallback=(_,leaf,_,_)=>leaf!=null && cert.RawData.SequenceEqual(leaf.RawData)
        }){BaseAddress=new Uri($"https://127.0.0.1:{port}")};
        Check((await client.GetAsync("/api/status")).StatusCode==HttpStatusCode.Unauthorized,"unauthorized");
        lan.BeginPairing();
        var qr=lan.Uri!;
        var payload=Convert.FromBase64String(qr.Split("&c=")[1].Replace('-','+').Replace('_','/')+"==");
        Check(payload.Length==112 && payload[0]==2 && payload[1]==1 &&
            BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(6))==port &&
            new Guid(payload.AsSpan(8,16),true)==settings.ServerId &&
            Convert.ToHexStringLower(payload.AsSpan(24,32))==pin,"compact v2");
        // Optional external decoder test exports only a synthetic offer with no usable credentials.
        if(args.Length==1)
        {
            var fixture=ClipWire.PairingUri(Guid.Empty,new string('0',64),IPAddress.Loopback,port,
                new ClipOffer(Guid.Empty,ClipWire.Url64(new byte[32]),DateTimeOffset.UnixEpoch));
            using var file=File.CreateText(args[0]);
            file.WriteLine(fixture);
            var demo=new ClipGroup(Guid.Empty,ClipWire.Url64(new byte[32]),"test");
            File.WriteAllBytes(args[0]+".cyr",demo.Seal(Guid.Empty,snapshot));
            File.WriteAllText(args[0]+".code",demo.Code());
            var grid=PairingGrid.Encode(fixture);
            for(int y=0;y<PairingGrid.N;y++)
                file.WriteLine(new string(Enumerable.Range(0,PairingGrid.N).Select(x=>grid[x,y]?'1':'0').ToArray()));
        }
        var offer=new {v=2,pairing_id=new Guid(payload.AsSpan(56,16),true),secret=ClipWire.Url64(payload[72..104]),
            client_id=Guid.NewGuid(),client_kind="android",client_name="synthetic"};
        using var paired=await client.PostAsJsonAsync("/api/pair",offer);
        Check(paired.StatusCode==HttpStatusCode.Created,"pair "+paired.StatusCode);
        using var result=JsonDocument.Parse(await paired.Content.ReadAsByteArrayAsync());
        var key=result.RootElement.GetProperty("access_token").GetString();
        Check(ClipWire.IsSecret(key) && store.Load().Devices.Single().TokenHash==ClipWire.Digest(key!), "stored grant");
        Check((await client.PostAsJsonAsync("/api/pair",offer)).StatusCode==HttpStatusCode.Forbidden,"reuse");
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",key);
        var start=DateTime.UtcNow;
        await Task.WhenAll(Enumerable.Range(0,5).Select(async _=>
        {
            for(int round=0;round<200;round++)
            {
                using var put=await client.PutAsJsonAsync("/api/clipboard",snapshot.Wire);
                Check(put.IsSuccessStatusCode,"PUT "+put.StatusCode);
                using var get=await client.GetAsync("/api/clipboard");
                using var json=JsonDocument.Parse(await get.Content.ReadAsByteArrayAsync());
                Check(get.IsSuccessStatusCode && ClipText.Parse(json.RootElement)==snapshot,"GET");
                using var query=new HttpRequestMessage(HttpMethod.Get,"/api/clipboard");
                query.Headers.IfNoneMatch.Add(new EntityTagHeaderValue("\""+snapshot.Hash+"\""));
                using var nm=await client.SendAsync(query);
                Check(nm.StatusCode==HttpStatusCode.NotModified,"etag");
            }
        }));
        Check(rx==1000 && lan.RecentlyConnected==1,"accepted writes and authenticated presence");
        Console.WriteLine($"3000 authenticated HTTPS requests passed in {(DateTime.UtcNow-start).TotalSeconds:0.00}s");
        lan.Update(lan.Settings with {Receive=false});
        Check((await client.PutAsJsonAsync("/api/clipboard",snapshot.Wire)).StatusCode==HttpStatusCode.Forbidden,"paused");
        lan.Update(lan.Settings with {Devices=[]});
        Check(lan.RecentlyConnected==0,"revoked device excluded from status");
        Check((await client.GetAsync("/api/status")).StatusCode==HttpStatusCode.Unauthorized,"revocation");
        lan.BeginPairing();
        var request=new {v=2,pairing_id=Guid.NewGuid(),secret=ClipWire.NewSecret(),client_id=Guid.NewGuid(),client_name="test"};
        Check((await client.PostAsJsonAsync("/api/pair/nearby",request)).StatusCode==HttpStatusCode.Accepted,"nearby");
        lan.Approve(lan.Pending!);
        Check((await client.PostAsJsonAsync("/api/pair/nearby",request)).StatusCode==HttpStatusCode.Created,"nearby accepted");
        lan.Stop();
        cancel.Cancel();
        try{await runner;}catch(OperationCanceledException){}
        Console.WriteLine("pair / reuse / permission / revocation passed");

        var account=new DavAccount("https://test.invalid","demo","fake","demo");
        var group=new ClipGroup(Guid.NewGuid(),ClipWire.NewSecret(),account.Binding);
        Check(ClipGroup.Parse(group.Code(),account)==group,"relay QR");
        var device=Guid.NewGuid();
        var sample=group.Seal(device,snapshot);
        Check(group.Open(device,sample)==snapshot && group.Open(Guid.NewGuid(),sample)==null,"device binding");
        sample[^1]^=1;
        Check(group.Open(device,sample)==null,"integrity");
        var mock=new MockDav(group,device);
        var delivered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dav = new ClipDav(account,group,device,()=>true,()=>true,
            (received,active)=> { if(active() && received.Text=="phone")delivered.TrySetResult();return Task.FromResult(true); },
            Console.WriteLine,mock);
        using var davCancel=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        dav.Changed(ClipText.Create("desktop",1)!);
        var pump=dav.Run(davCancel.Token);
        await mock.Uploaded.Task.WaitAsync(davCancel.Token);
        dav.Changed(null);
        await delivered.Task.WaitAsync(davCancel.Token);
        davCancel.Cancel();
        try{await pump;}catch(OperationCanceledException){}
        Check(mock.Attempts==2,"retry after offline");
        Console.WriteLine("WebDAV outage retry and Android profile received");
    }
    finally
    {
        foreach(var leaf in new[]{"settings.dat","identity.dat","history.dat"}) File.Delete(Path.Combine(folder.FullName,leaf));
        folder.Delete();
    }
}
catch(Exception failure)
{
    Console.Error.WriteLine($"Test failed ({failure.GetType().Name}, 0x{failure.HResult:X8}): {failure.Message}");
    Environment.ExitCode=1;
}

sealed class MockDav(ClipGroup group,Guid device):HttpMessageHandler
{
    private readonly Guid phone=Guid.NewGuid();
    public int Attempts;
    public TaskCompletionSource Uploaded=new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
    {
        if(req.Method.Method=="MKCOL")return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
        if(req.RequestUri?.AbsolutePath.StartsWith("/CyIME-Sync/"+group.Id+"/clip/")!=true)throw new Exception("unexpected path");
        if(req.Method.Method=="PROPFIND")return new HttpResponseMessage(HttpStatusCode.MultiStatus)
        {Content=new StringContent($"<d:multistatus xmlns:d='DAV:'><d:response><d:href>/{phone}.cyr</d:href></d:response></d:multistatus>")};
        if(req.Method==HttpMethod.Put)
        {
            if(++Attempts==1)throw new HttpRequestException("offline");
            var value=await req.Content!.ReadAsByteArrayAsync(ct);
            if(group.Open(device,value)?.Text!="desktop")throw new Exception("upload");
            Uploaded.TrySetResult();
            return new HttpResponseMessage(HttpStatusCode.Created);
        }
        return new HttpResponseMessage(HttpStatusCode.OK) { Content=new ByteArrayContent(group.Seal(phone,ClipText.Create("phone",ClipText.Now)!)) };
    }
}
