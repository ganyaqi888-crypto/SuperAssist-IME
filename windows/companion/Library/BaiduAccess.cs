using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SuperAssist;

// Android uses the same public application and authorization-code exchange broker.
// Never pass library contents to the broker. No application secret ships in this client.
internal sealed partial class BaiduAccess
{
    internal const string Origin="https://superassist-baidu-auth.ganyaqi888.workers.dev";
    internal const string ClientId="L5Jsv7AuwEydURiJE1dStxIxZZWpFjMd";
    internal const string Root="/apps/超级助手输入法/";
    internal static readonly HttpClient Http=new(new HttpClientHandler{UseCookies=false,AllowAutoRedirect=false}) {Timeout=TimeSpan.FromMinutes(3)};
    private readonly HttpClient client;
    private readonly string id=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    private readonly string proof=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    private long validUntil;
    internal static bool LoginPending => Volatile.Read(ref pendingUntil)>Now;
    private static long pendingUntil;
    // Bind a transfer to this exact login, including reauthorization of the same user.
    private sealed record Login(BaiduAccess Account,string Identity,CancellationTokenSource Lifetime);
    private static Login? active;
    internal static string ActiveIdentity=>Volatile.Read(ref active)?.Identity??"";
    internal static BaiduAccess? ActiveAccount=>Volatile.Read(ref active)?.Account;
    internal static event Action? ActiveChanged;
    internal CancellationToken ActiveLifetime=>Volatile.Read(ref active) is {} session && session.Account==this
        ?session.Lifetime.Token:throw new InvalidDataException("百度账号已变更，请重新连接。");
    internal void Activate()=>Change(new(this,Binding["baidu-".Length..],new()));
    internal static void Deactivate()=>Change(null);
    private static void Change(Login? next)
    {
        var previous=Interlocked.Exchange(ref active,next);
        if(previous==null && next==null)return;
        previous?.Lifetime.Cancel();
        ActiveChanged?.Invoke();
    }
    internal static void EndLogin()=>Volatile.Write(ref pendingUntil,0);
    private string token="";
    private long expires;
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    internal string AccountId {get;private set;}="";
    internal string Name {get;private set;}="";
    internal string Binding => AccountId!="" ? "baidu-"+Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(AccountId))) : throw new InvalidDataException("请授权百度网盘。");
    internal BaiduAccess(HttpClient? mock=null){client=mock??Http;}

    private async Task<JsonElement> Exchange(string operation,object data,CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        using var req=new HttpRequestMessage(HttpMethod.Post,$"{Origin}/v1/sessions/{id}/{operation}");
        req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",proof);
        req.Headers.UserAgent.ParseAdd("SuperAssist/1.0");
        req.Content=new StringContent(JsonSerializer.Serialize(data),Encoding.UTF8,"application/json");
        using var response=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,limit.Token);
        if(response.StatusCode==HttpStatusCode.Unauthorized)throw new InvalidDataException("百度网盘授权已失效，请重新授权。");
        return JsonSerializer.Deserialize<JsonElement>(await LibraryDav.ReadBounded(response,65536,limit.Token));
    }
    internal async Task<Uri> StartAsync(CancellationToken ct)
    {
        string? link=(await Exchange("start",new {},ct)).GetProperty("authorization_url").GetString();
        if(!Uri.TryCreate(link,UriKind.Absolute,out var parsed)||parsed.Scheme!="https"||parsed.UserInfo!=""||parsed.Port!=443||
           parsed.Host!="openapi.baidu.com"||parsed.AbsolutePath!="/oauth/2.0/authorize"||parsed.Fragment!="")
            throw new InvalidDataException("百度授权网址校验失败。");
        var q=System.Web.HttpUtility.ParseQueryString(parsed.Query);
        if(q["client_id"]!=ClientId||q["state"]!=id||q["response_type"]!="code"||q["redirect_uri"]!="oob")
            throw new InvalidDataException("百度授权参数校验失败。");
        validUntil=Now+300000;
        Volatile.Write(ref pendingUntil,validUntil);
        return parsed;
    }
    internal async Task LoginAsync(string code,CancellationToken ct)
    {
        if(validUntil<=Now || code.Length is <16 or >1024 || !code.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '~' or '.'))
            throw new InvalidDataException("请输入本次授权码，超时后请重新发起。");
        validUntil=0;
        await Verify(await Exchange("exchange",new{code,state=id},ct),ct);
    }
    private async Task Verify(JsonElement result,CancellationToken ct)
    {
        var access=result.GetProperty("access_token").GetString();
        var expiry=result.GetProperty("expires_at").GetInt64();
        if(string.IsNullOrWhiteSpace(access)||access.Length>8192||expiry<=Now||expiry>Now+31536000000||!result.GetProperty("renewable").GetBoolean())
            throw new InvalidDataException("百度授权信息不完整。");
        using var response=await client.GetAsync("https://pan.baidu.com/rest/2.0/xpan/nas?method=uinfo&access_token="+Uri.EscapeDataString(access),HttpCompletionOption.ResponseHeadersRead,ct);
        var info=JsonSerializer.Deserialize<JsonElement>(await LibraryDav.ReadBounded(response,65536,ct));
        var uk=info.GetProperty("uk").ToString();
        if(info.GetProperty("errno").GetInt32()!=0||uk.Length is 0 or >32||!uk.All(char.IsAsciiDigit)||AccountId!=""&&uk!=AccountId)
            throw new InvalidDataException("百度账号不符，已停止同步。");
        Name=info.TryGetProperty("netdisk_name",out var n)?new string(n.ToString().Where(c=>!char.IsControl(c)).Take(80).ToArray()):"百度账号";
        AccountId=uk;token=access;expires=expiry;
    }
    private readonly SemaphoreSlim tokenLock=new(1,1);
    internal async Task<string> TokenAsync(CancellationToken ct)
    {
        await tokenLock.WaitAsync(ct);
        try
        {
            if(AccountId=="")throw new InvalidDataException("请先登录百度网盘。");
            if(expires<Now+90000)await Verify(await Exchange("token",new{},ct),ct);
            return token;
        }
        finally{tokenLock.Release();}
    }
    internal async Task LogoutAsync(CancellationToken ct)
    {
        await tokenLock.WaitAsync(ct);
        try{AccountId="";token="";expires=0;validUntil=0;}
        finally{tokenLock.Release();}
        await Exchange("revoke",new{},ct);
    }
}
