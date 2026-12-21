using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SuperAssist;

// Run in the isolated translation suite. Does not open WPF,
// touch a real target, use a microphone or make any service requests.
internal static class VoicePreviewTests
{
    static void Require(bool value)
    {
        if(!value)throw new InvalidOperationException("Voice preview invariant failed");
    }
    public static async Task Run()
    {
        var received=new List<string>();
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var next=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel=new CancellationTokenSource();
        await using(var preview=new VoicePreview(cancel,async text=>{
            received.Add(text);
            if(received.Count==1){started.SetResult();await hold.Task;}
            else next.TrySetResult();
            return true;
        },()=>true)){
            preview.Report("第一句");
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            for(int i=0;i<1000;i++)preview.Report(i.ToString());
            preview.Report("第一句\r\n第二句");
            hold.SetResult();
            await next.Task.WaitAsync(TimeSpan.FromSeconds(3));
            preview.Report("第一句\r\n第二句");
            await Task.Delay(270);
            await preview.Drain();
            preview.Report("迟到的结果");
            Require(!cancel.IsCancellationRequested && received.Count==2 &&
                received[0]=="第一句" && received[1]=="第一句，第二句");
        }
        using var rejected=new CancellationTokenSource();
        await using(var preview=new VoicePreview(rejected,_=>Task.FromResult(false),()=>true)){
            preview.Report("拒绝预编辑");
            Require(await Task.Run(()=>rejected.Token.WaitHandle.WaitOne(3000)));
        }
        using var silent=new CancellationTokenSource();
        await using(var preview=new VoicePreview(silent,_=>throw new Exception(),()=>false)){
            Require(await Task.Run(()=>silent.Token.WaitHandle.WaitOne(3500)));
        }
        Console.WriteLine("Voice preview coalescing, drain, rejection and heartbeat passed");
    }
}
