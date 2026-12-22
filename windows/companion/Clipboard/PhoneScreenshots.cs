#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace SuperAssist;

// v1 has no device or capture timestamp field. Only newly delivered blobs
// with a recognizable capture time can qualify; never scan heads for work.
internal sealed class PhoneScreenshotGate(string identity,bool replace)
{
    internal sealed record Pending(LibraryItem Item,long Taken,uint Sequence);
    private const int MaxAge=120_000;
    private static readonly Regex dated=new(
        @"^(?:screen[ _-]?shot|截图|截屏|屏幕截图|螢幕截圖|螢幕擷取畫面|スクリーンショット)[ _-]*(\d{4})[-_.]?(\d\d)[-_.]?(\d\d)[ _T.-]*(\d\d)[-_.]?(\d\d)[-_.]?(\d\d)[^\\/]*\.(?:png|jpe?g|webp)$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex pcName=new(@"^截图-\d{8}-\d{6}\.png$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private HashSet<string>? seen;
    private long cutoff;
    private Pending? latest;
    private Pending? decoding;
    internal bool Ready=>seen!=null;
    internal bool Replace=>replace;
    internal bool Bound(string binding)=>identity.Length==64 && binding=="baidu-"+identity;
    internal void Begin(HashSet<string> baseline,long now){seen=baseline;cutoff=now;latest=decoding=null;}
    internal void Invalidate(long now){cutoff=Math.Max(cutoff,now);latest=decoding=null;}
    internal void Ignore(string hash)
    {
        seen?.Add(hash);
        if(latest?.Item.Hash==hash)latest=null;
        if(decoding?.Item.Hash==hash)decoding=null;
    }
    internal static long CaptureTime(string filename)
    {
        if(filename.Length>255 || pcName.IsMatch(filename))return 0;
        var match=dated.Match(filename);
        if(!match.Success)return 0;
        var digits=string.Concat(match.Groups.Cast<Group>().Skip(1).Select(g=>g.Value));
        return DateTimeOffset.TryParseExact(digits,"yyyyMMddHHmmss",CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,out var stamp)?stamp.ToUnixTimeMilliseconds():0;
    }
    internal void Offer(LibraryItem item,uint expected,long now)
    {
        if(seen==null || expected==0 || item.Kind!="image" || item.Deleted || item.Parents.Length!=0 ||
            item.Bytes is <=0 or >33_554_432 || item.Time<=cutoff || item.Time>now || now-item.Time>MaxAge)return;
        long taken=CaptureTime(item.Filename);
        if(taken<=cutoff || taken>item.Time+1000 || taken>now || now-taken>MaxAge || !seen.Add(item.Hash))return;
        latest=new(item,taken,expected);
        cutoff=taken;
    }
    internal Pending? Take(ClipboardPanel.TimelineRow[] rows,long now)
    {
        if(latest is not {} candidate || now-candidate.Taken>MaxAge)return null;
        if(!rows.Any(x=>x.Attachment?.Revision==candidate.Item.Revision && x.Attachment.Hash==candidate.Item.Hash))return null;
        latest=null;
        return decoding=candidate;
    }
    internal void Recheck(Pending pending)
    {
        if(decoding==pending && latest==null)latest=pending;
    }
    internal bool CanFinish(Pending pending,long now,uint current) =>
        decoding==pending && pending.Taken==cutoff && now>=pending.Taken && now-pending.Taken<=MaxAge && current==pending.Sequence;
}

public sealed partial class ClipboardPanel
{
    // Win+V may return just a bitmap without our private clipboard format.
    // Keep at most 25 fingerprints, never the original images.
    internal sealed class PhoneBitmaps
    {
        private readonly Queue<string> hashes=new();
        internal void Remember(byte[] dib)
        {
            hashes.Enqueue(Convert.ToHexStringLower(SHA256.HashData(dib)));
            if(hashes.Count>25)hashes.Dequeue();
        }
        internal void Clear()=>hashes.Clear();
        internal async Task<bool> Contains(BitmapSource image,CancellationToken ct)
        {
            if(hashes.Count==0 || image.PixelWidth>1152 || image.PixelHeight>1152)return false;
            var hash=await Task.Run(()=>Convert.ToHexStringLower(SHA256.HashData(PhoneClipboardWriter.Encode(image))),ct);
            return hashes.Contains(hash);
        }
    }
    private readonly PhoneBitmaps phoneBitmaps=new();
    private PhoneScreenshotGate? phoneGate;
    private uint lastPhoneWrite;
    private readonly System.Windows.Controls.CheckBox phone=Toggle("将手机新截图写入 Windows 剪贴板");
    private readonly System.Windows.Controls.CheckBox replaceCurrent=Toggle("允许新截图替换当前剪贴板");
    private readonly System.Windows.Controls.TextBlock phoneState=Hint("");
    private static bool PhoneAccountCurrent(PhoneScreenshotGate gate)=>
        !BaiduAccess.LoginPending && gate.Bound("baidu-"+BaiduAccess.ActiveIdentity);

    private void RestoreShots()
    {
        try{
            if(store.Shots(BaiduAccess.ActiveIdentity) is not bool replace)return;
            phone.IsChecked=true;
            replaceCurrent.IsChecked=replace;
            SetPhoneMode(false);
        }catch(Exception){phoneState.Text="未恢复截图设置，请重新开启。";}
    }
    private void SetPhoneMode(bool save=true)
    {
        if(demo || disposed)return;
        if(phone.IsChecked!=true){StopPhone("已关闭，历史图片仍可手动复制。");return;}
        var identity=BaiduAccess.ActiveIdentity;
        if(identity.Length!=64 || BaiduAccess.LoginPending){
            StopPhone("请先在资料库登录百度账号并同步附件。");return;
        }
        if(listener==null && !Listen()){
            StopPhone("无法监听剪贴板变化，请稍后重试。");return;
        }
        if(save)try{store.SetShots(identity,replaceCurrent.IsChecked==true);}
        catch(Exception){StopPhone("无法保存截图设置，请重试。");return;}
        replaceCurrent.IsEnabled=true;
        Volatile.Write(ref phoneGate,new PhoneScreenshotGate(identity,replaceCurrent.IsChecked==true));
        phoneState.Text="正在核对已有图片…";
        UpdateConnection();
        ReadArchive();
    }
    private void StopPhone(string message)
    {
        try{store.SetShots("",false);}catch(Exception){message+=" 无法清除上次设置。";}
        Volatile.Write(ref phoneGate,null);
        phone.IsChecked=replaceCurrent.IsChecked=replaceCurrent.IsEnabled=false;
        lastPhoneWrite=0;
        phoneState.Text=message;
        if(!syncSession && !localHistory)StopListening();
        UpdateConnection();
    }
    private async Task WritePhoneShot(PhoneScreenshotGate gate,PhoneScreenshotGate.Pending pending,int version)
    {
        var ct=boardLifetime.Token;
        var item=pending.Item;
        try{
            if(demo || disposed || !PhoneAccountCurrent(gate) ||
                !gate.CanFinish(pending,ClipText.Now,GetClipboardSequenceNumber()))return;
            var dib=await Task.Run(async ()=>{
                if(!await inbox.ValidAsync(item,ct))return null;
                ct.ThrowIfCancellationRequested();
                // Only the automatic copy is reduced to fit the Win+V bitmap budget.
                var bytes=PhoneClipboardWriter.Encode(MediaPreview.Picture(inbox.Blob(item),1152));
                var state=inbox.Read();
                return gate.Bound(state.Binding) && ContainsAttachment(state,item)?bytes:null;
            },ct);
            if(disposed || gate!=phoneGate || !PhoneAccountCurrent(gate) || dib==null ||
                !gate.CanFinish(pending,ClipText.Now,GetClipboardSequenceNumber()))return;
            if(version!=Volatile.Read(ref inboxVersion)){
                gate.Recheck(pending);
                inboxDelay.Start();
                return;
            }
            if(listener!=null && PhoneClipboardWriter.TryWrite(listener.Handle,dib,
                pending.Sequence,lastPhoneWrite,out var written,gate.Replace)){
                sequence=lastPhoneWrite=written;
                InvalidateOutbound();
                phoneBitmaps.Remember(dib);
                phoneState.Text="已写入新截图。Win+V 收录取决于系统设置。";
            }else phoneState.Text="未确认写入，可从时间线手动复制新截图。";
        }catch(Exception){
            if(!disposed && gate==phoneGate)phoneState.Text="未写入新截图，可在时间线中手动复制。";
        }
    }
}
