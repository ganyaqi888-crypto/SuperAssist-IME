#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace SuperAssist;

// A single sender owns the device file. Failed calls keep only the latest eligible copy in RAM.
internal sealed class ClipBaidu(IBaiduClipStore store,ClipGroup group,Guid device,Func<bool> canSend,Func<bool> canReceive,
    Func<ClipText,Func<bool>,Task<bool>> deliver,Action<string> report)
{
    private readonly Channel<bool> wake=Channel.CreateBounded<bool>(1);
    private readonly Dictionary<Guid,string> known=[];
    private ClipText? pending;
    private long last=ClipText.Now;
    private volatile bool connected,retrying;
    internal bool Connected=>connected;
    internal bool Retrying=>retrying;
    internal bool Sending=>Volatile.Read(ref pending)!=null;

    // Only accept the exact canonical Baidu code for this authorized identity. No service URL or token.
    internal static ClipGroup Join(string code,string binding)
    {
        var parts=code.Trim().Split('&');
        if(parts.Length!=4 || !parts[1].StartsWith("g=",StringComparison.Ordinal) ||
            !Guid.TryParseExact(parts[1][2..],"D",out var id) || id==Guid.Empty || !parts[2].StartsWith("k=",StringComparison.Ordinal) ||
            !ClipWire.IsSecret(parts[2][2..]))throw new InvalidDataException();
        var group=new ClipGroup(id,parts[2][2..],binding);
        if(group.BaiduCode()!=code.Trim())throw new InvalidDataException();
        return group;
    }

    internal void Changed(ClipText? clip)
    {
        if(clip!=null && (!canSend() || clip.Sensitive || clip.Size is <=0 or >ClipText.MaxSize || clip.Stamp<=0))
            clip=null;
        Volatile.Write(ref pending,clip);
        if(clip!=null)wake.Writer.TryWrite(true);
    }

    private async Task Poll(CancellationToken ct)
    {
        bool Active()=>!ct.IsCancellationRequested && canReceive() && !Sending;
        ClipText? newest=null;
        Dictionary<Guid,string> updates=[];
        foreach(var row in await store.List(ct))
        {
            if(!Active())return;
            if(row.Device==device || row.Size is <32 or >524288)continue;
            if(row.Version!="" && known.TryGetValue(row.Device,out var seen) && seen==row.Version)continue;
            var frame=await store.Get(row,ct);
            if(frame.Length!=row.Size)throw new IOException();
            var clip=group.Open(row.Device,frame);
            if(clip!=null && clip.Stamp>last && (newest==null || clip.Stamp>newest.Stamp))newest=clip;
            if(row.Version!="")updates[row.Device]=row.Version;
        }
        if(!Active())return;
        if(newest!=null)
        {
            if(!await deliver(newest,Active))throw new IOException();
            last=newest.Stamp;
            report("已接收百度网盘加密文字");
        }
        // A failed download, changed local clipboard or busy OS must not consume anyone's version.
        if(known.Count>128)known.Clear();
        foreach(var update in updates)known[update.Key]=update.Value;
    }

    internal async Task Exchange(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var local=Volatile.Read(ref pending);
        if(local!=null)
        {
            if(local.Stamp>last && canSend())
            {
                var frame=group.Seal(device,local);
                if(!ReferenceEquals(local,Volatile.Read(ref pending)) || !canSend())return;
                await store.Put(device,frame,ct);
                ct.ThrowIfCancellationRequested();
                last=local.Stamp;
                report("最新文字已加密上传到百度网盘");
            }
            Interlocked.CompareExchange(ref pending,null,local);
        }
        else if(canReceive())await Poll(ct);
    }

    internal static int RetrySeconds(int failures)=>Math.Min(120,5<<Math.Min(5,failures));

    internal async Task Run(CancellationToken ct)
    {
        int failures=0;
        while(!ct.IsCancellationRequested)
        {
            wake.Reader.TryRead(out _);
            try
            {
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(35));
                var sending=Sending;
                var receiving=canReceive();
                if(sending || receiving)
                {
                    await Exchange(limit.Token);
                    ct.ThrowIfCancellationRequested();
                    connected=true;
                    retrying=false;
                    failures=0;
                    if(sending)continue;
                }
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){return;}
            catch(Exception)
            {
                connected=false;
                retrying=true;
                int seconds=RetrySeconds(failures++);
                report($"百度网盘同步暂未完成，{seconds} 秒后重试。请检查网络和授权。");
                await Task.Delay(TimeSpan.FromSeconds(seconds),ct);
                continue;
            }
            using var pause=CancellationTokenSource.CreateLinkedTokenSource(ct);
            pause.CancelAfter(TimeSpan.FromSeconds(3));
            try {await wake.Reader.ReadAsync(pause.Token);}
            catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
        }
    }
}
