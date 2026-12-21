using System;
using System.Threading;
using System.Threading.Tasks;

namespace SuperAssist;

// One sender per recording. The recognizer reports complete snapshots, so
// a slow host only needs the latest one. Never queue a late partial behind
// the final review, and never retry an ambiguous final acknowledgement.
internal sealed class VoicePreview : IProgress<string>, IAsyncDisposable
{
    readonly CancellationTokenSource discard;
    readonly CancellationTokenSource stop=new();
    readonly Func<string,Task<bool>> preview;
    readonly Func<bool> check;
    readonly Task worker;
    string? pending;
    int closed;
    internal VoicePreview(CancellationTokenSource discard,Func<string,Task<bool>> preview,Func<bool> check)
    {
        this.discard=discard;this.preview=preview;this.check=check;
        worker=Task.Run(Pump);
    }
    public void Report(string text)
    {
        if(Volatile.Read(ref closed)==0 && !discard.IsCancellationRequested)
            Interlocked.Exchange(ref pending,text);
    }
    async Task Pump()
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(120));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,discard.Token);
        long last=Environment.TickCount64;
        string prior="";
        try{
            while(await timer.WaitForNextTickAsync(linked.Token).ConfigureAwait(false)){
                string? text=Interlocked.Exchange(ref pending,null);
                if(text!=null && text.Length<=4096){
                    text=DictationReview.Format(text);
                    if(text.Length>0 && text!=prior){
                        if(!await preview(text).ConfigureAwait(false)){discard.Cancel();return;}
                        prior=text;last=Environment.TickCount64;
                    }
                }
                if(Environment.TickCount64-last>=1200){
                    if(!check()){discard.Cancel();return;}
                    last=Environment.TickCount64;
                }
            }
        }
        catch(OperationCanceledException) when(linked.IsCancellationRequested){}
        catch{discard.Cancel();}
    }
    internal async Task Drain()
    {
        Interlocked.Exchange(ref closed,1);
        stop.Cancel();
        await worker.ConfigureAwait(false);
    }
    public async ValueTask DisposeAsync()
    {
        await Drain().ConfigureAwait(false);
        stop.Dispose();
    }
}
