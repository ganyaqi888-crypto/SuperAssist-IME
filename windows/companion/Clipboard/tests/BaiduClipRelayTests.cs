using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SuperAssist;

internal sealed class BaiduClipRelayTests : IBaiduClipStore
{
    private readonly Dictionary<Guid,byte[]> files=[];
    private int downloads,uploads;
    private Guid? broken;
    private bool offline,unversioned;
    private Action? onPut;
    public Task Put(Guid device,byte[] frame,CancellationToken ct)
    {
        if(offline)throw new IOException();
        uploads++;
        onPut?.Invoke();
        files[device]=frame;
        return Task.CompletedTask;
    }
    public Task<IReadOnlyList<BaiduClipEntry>> List(CancellationToken ct)
    {
        var rows=files.Select(x=>new BaiduClipEntry(x.Key,unversioned?"":Convert.ToBase64String(x.Value),1,x.Value.Length));
        return Task.FromResult<IReadOnlyList<BaiduClipEntry>>(rows.ToArray());
    }
    public Task<byte[]> Get(BaiduClipEntry entry,CancellationToken ct)
    {
        downloads++;
        if(broken==entry.Device)throw new IOException();
        return Task.FromResult(files[entry.Device]);
    }
    private static void Check(bool ok,string what)
    {
        if(!ok)throw new Exception("Baidu relay failed: "+what);
    }
    private static async Task Failure(Func<Task> exchange)
    {
        try{await exchange();throw new Exception("Expected failure");}catch(IOException){}
    }
    internal static async Task Run()
    {
        const string binding="baidu-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var group=new ClipGroup(Guid.NewGuid(),ClipWire.NewSecret(),binding);
        var code=group.BaiduCode();
        Check(ClipBaidu.Join(code,binding)==group && PairingGrid.Encode(code).Length>0,"QR");
        foreach(var bad in new[]{group.Code(),code+"&u="+binding,code.Replace(binding,"baidu-"+new string('b',64)),
                    code.Replace(group.Id.ToString(),Guid.Empty.ToString())})
        {
            try{ClipBaidu.Join(bad,binding);throw new Exception("Invalid code accepted");}catch(InvalidDataException){}
        }
        var store=new BaiduClipRelayTests();
        var device=Guid.NewGuid();
        var phone=Guid.NewGuid();
        var tablet=Guid.NewGuid();
        bool receive=true,send=true,busy=false;
        var written=new List<ClipText>();
        var order=new ClipOrder();
        var client=new ClipBaidu(store,group,device,()=>send,()=>receive,
            (clip,allowed)=>Task.FromResult(allowed() && order.Accept(clip,_=>{
                if(busy)return false;
                written.Add(clip);return true;
            })),_=>{});
        var t=ClipText.Now+10;
        ClipText Item(string text)=>ClipText.Create(text,++t)!;
        Task Tick()=>client.Exchange(CancellationToken.None);
        foreach(var secret in new[]{code,"123456","密码：不可发送","token=demo","验证码 1234"})
        {
            client.Changed(Item(secret));
            await Tick();
        }
        send=false;client.Changed(Item("send disabled"));await Tick();send=true;
        Check(store.uploads==0,"privacy");
        store.offline=true;
        client.Changed(Item("outage"));
        await Failure(Tick);
        Check(client.Sending && ClipBaidu.RetrySeconds(0)==5 && ClipBaidu.RetrySeconds(10)==120,"retry");
        for(int i=0;i<10000;i++)client.Changed(Item("本机突发 "+i));
        store.offline=false;
        var next=Item("in flight");
        store.onPut=()=>client.Changed(next);
        await Tick();
        Check(group.Open(device,store.files[device])?.Text=="本机突发 9999" && client.Sending,"conflation");
        store.onPut=null;await Tick();client.Changed(next);await Tick();await Tick();
        Check(store.uploads==2 && store.downloads==0 && !client.Sending && group.Open(device,store.files[device])==next,"no echo");
        store.files[phone]=group.Seal(phone,Item("手机新内容"));
        store.files[tablet]=group.Seal(tablet,Item("secret=never"));
        store.broken=tablet;
        await Failure(Tick);
        store.broken=null;busy=true;
        await Failure(Tick);
        busy=false;receive=false;
        await Tick();Check(written.Count==0,"receive disabled");
        receive=true;await Tick();await Tick();
        Check(written.Single().Text=="手机新内容","retry failed batch and OS write");
        var gets=store.downloads;await Tick();
        Check(gets==store.downloads,"version cache");
        store.unversioned=true;
        for(int i=0;i<1000;i++)
        {
            var fresh=Item($"手机 {i} 汉字 🌍");
            store.files[phone]=group.Seal(phone,fresh);
            if(i%2==0)order.Accept(fresh,_=>{written.Add(fresh);return true;}); // same LAN delivery
            await Tick();await Tick();
            Check(written.Count==i+2 && written[^1]==fresh,"no duplicate and no missing version");
        }
        Check(store.uploads==2,"never retransmit received");
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        store.offline=true;
        client.Changed(Item("retry timer"));
        var runner=client.Run(cancel.Token);
        Check(client.Retrying,"backoff started");
        store.offline=false;
        while(!client.Connected || client.Sending)await Task.Delay(40,cancel.Token);
        cancel.Cancel();
        try{await runner;}catch(OperationCanceledException){}
        Check(store.uploads==3 && group.Open(device,store.files[device])?.Text=="retry timer","automatic retry");
        Console.WriteLine("Baidu relay passed: 10000-copy burst, 1000 LAN/cloud dedup cycles, partial batch, OS busy, actual timed retry.");
    }
}
