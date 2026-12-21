using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SuperAssist;

internal sealed partial class ClipLan
{
    private readonly ConcurrentDictionary<Guid,bool> failed=new();
    private readonly ConcurrentDictionary<Guid,long> lastContact=new();
    internal int RecentlyConnected=>Settings.Devices.Count(x=>lastContact.TryGetValue(x.Device,out var seen)
        && Environment.TickCount64-seen<30000);
    internal bool PushFailed=>Settings.Devices.Any(x=>failed.ContainsKey(x.Device));
    private int sending;
    internal bool Sending=>Volatile.Read(ref sending)>0;
    private bool Register(ClipGrant grant,IPAddress remote,JsonElement body)
    {
        if(!ClipWire.IsLan(remote)||body.GetProperty("v").GetInt32()!=2||
            body.GetProperty("client_id").GetGuid()!=grant.Client||
            body.GetProperty("id").GetGuid()==Guid.Empty)return false;
        var p=body.GetProperty("port").GetInt32();
        var hash=body.GetProperty("fingerprint").GetString()?.ToLowerInvariant();
        var token=body.GetProperty("token").GetString();
        if(p is <1024 or >65535 || hash is not {Length:64}||!hash.All(char.IsAsciiHexDigit)||!ClipWire.IsSecret(token))return false;
        var next=grant with{PushOrigin=new UriBuilder("https",remote.ToString(),p).Uri.GetLeftPart(UriPartial.Authority),PushPin=hash,PushToken=token};
        lock(gate){
            if(stopped||!settings.Enabled||!settings.Devices.Contains(grant))return false;
            if(next!=grant)Update(settings with{Devices=settings.Devices.Select(d=>d==grant?next:d).ToArray()});
        }
        return true;
    }
    internal async Task Push(ClipText clip,CancellationToken ct)
    {
        if(clip.Sensitive)return;
        await Task.WhenAll(Settings.Devices.Select(async grant=>{
            if(!System.Uri.TryCreate(grant.PushOrigin,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.Port<1024||
                uri.UserInfo!=""||!IPAddress.TryParse(uri.Host,out var ip)||!ClipWire.IsLan(ip)||
                grant.PushPin is not {Length:64}||!ClipWire.IsSecret(grant.PushToken))return;
            Interlocked.Increment(ref sending);
            try{
                using var client=new HttpClient(new HttpClientHandler{
                    UseProxy=false,AllowAutoRedirect=false,UseCookies=false,
                    ServerCertificateCustomValidationCallback=(_,cert,_,_)=>cert!=null&&
                        ClipWire.Same(Convert.ToHexStringLower(SHA256.HashData(cert.RawData)),grant.PushPin)
                }){Timeout=TimeSpan.FromSeconds(4)};
                using var request=new HttpRequestMessage(HttpMethod.Put,new Uri(uri,"/api/clipboard")){Content=new StringContent(JsonSerializer.Serialize(clip.Wire,Options),Encoding.UTF8,"application/json")};
                request.Headers.Authorization=new("Bearer",grant.PushToken);
                lock(gate){
                    if(stopped||ct.IsCancellationRequested||!settings.Enabled||!settings.Send||
                        !settings.Devices.Contains(grant)||outbound()!=clip)return;
                }
                using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
                reply.EnsureSuccessStatusCode();
                lastContact[grant.Device]=Environment.TickCount64;
                failed.TryRemove(grant.Device,out _);
            }catch(Exception)when(!ct.IsCancellationRequested){failed[grant.Device]=true;}
            catch(OperationCanceledException){}
            finally{Interlocked.Decrement(ref sending);}
        }));
    }
}
