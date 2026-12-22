using System;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SuperAssist;

// The user opts in per desktop session. Take a snapshot before microphone start.
// Changing the profile or revoking consent cancels in-flight requests.
internal sealed class DictationReview : IDisposable
{
    private CancellationTokenSource? grant;
    internal readonly record struct Permission(AssistantProfile? Service,CancellationToken Revoked);
    internal Permission Current {get;private set;}
    internal void Allow(AssistantProfile? profile)
    {
        grant?.Cancel(); grant?.Dispose();grant=null;Current=default;
        if(profile?.Valid!=true)return;
        grant=new();
        Current=new(profile,grant.Token);
    }
    internal void Release()=>Allow(null);
    public void Dispose()=>Release();

    internal static string Format(string raw)
    {
        // Only join segments produced by speech endpointing; keep prices and English tokens intact.
        var lines=raw.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(lines.Length<2)return raw.Trim();
        var s=new System.Text.StringBuilder(lines[0]);
        for(int i=1;i<lines.Length;i++)
        {
            char last=s[^1],next=lines[i][0];
            if(last is >= '\u3400' and <= '\u9fff' && next is >= '\u3400' and <= '\u9fff')s.Append('，');
            else if(!"。！？；，、".Contains(last))s.Append(' ');
            s.Append(lines[i]);
        }
        return s.ToString();
    }
    static readonly Regex hardFacts=new(
        @"[零〇一二两三四五六七八九十百千万亿点半]+|不|没|无|未|勿|否|禁止|拒绝|含税|含运费|以上|以下|以内|以外|最早|最晚|[a-zA-Z]+\d*|\d+|[％%￥$€£]",
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(150));
    static bool Conservative(string a,string b)
    {

        static string Core(string s)=>string.Concat(s.Where(char.IsLetterOrDigit));
        var x=Core(a);var y=Core(b);
        // Bound edits and reject rewrites even if numeric checks happen to pass.
        int allowed=Math.Min(80,x.Length/12+1);
        if(x.Length<3||Math.Abs(x.Length-y.Length)>allowed||y.Length==0)return false;
        var prev=Enumerable.Range(0,y.Length+1).ToArray();
        var next=new int[y.Length+1];
        for(int i=1;i<=x.Length;i++)
        {
            int lo=Math.Max(1,i-allowed),hi=Math.Min(y.Length,i+allowed);
            next[lo-1]=lo==1?i:allowed+1;
            if(hi<y.Length)next[hi+1]=allowed+1;
            for(int j=lo;j<=hi;j++)
                next[j]=Math.Min(prev[j-1]+(x[i-1]==y[j-1]?0:1),1+Math.Min(prev[j],next[j-1]));
            (prev,next)=(next,prev);
        }
        return prev[y.Length]<=allowed;
    }
    internal static async Task<ReviewedText> Finish(string raw,Permission permission,CancellationToken cancel,
        int timeoutMs=12000,HttpClient? client=null,bool preserveLines=false)
    {
        cancel.ThrowIfCancellationRequested();
        var original=preserveLines?raw.Trim():Format(raw);
        if(original.Length==0||permission.Service==null||permission.Revoked.IsCancellationRequested)return new(original);
        if(original.Length>12000)return new(original,Warning:"超出校对长度，已保留听写");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel,permission.Revoked);
        limit.CancelAfter(timeoutMs);
        try
        {
            var review=await DraftTranslator.Assist(permission.Service,original,1,Language.Detect,Language.Chinese,limit.Token,client).ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
            if(review.Warning.Length>0)return new(original,Warning:"AI 结果未通过校验，已保留原文");
            if (preserveLines)
            {
                static string Label(string s)
                {
                    int end = s.IndexOf('　');
                    return end >= 0 && s.StartsWith("说话人",StringComparison.Ordinal) ? s[..end] : "";
                }
                if (!original.ReplaceLineEndings("\n").Split('\n').Select(Label)
                    .SequenceEqual(review.Text.ReplaceLineEndings("\n").Split('\n').Select(Label)))
                    return new(original,Warning:"分段或说话人有变化，已保留原文");
            }
            if(!hardFacts.Matches(original).Select(x=>x.Value).SequenceEqual(hardFacts.Matches(review.Text).Select(x=>x.Value),StringComparer.OrdinalIgnoreCase))
                return new(original,Warning:"数字、否定词或关键字有变化，已保留原文");
            if(!Conservative(original,review.Text))return new(original,Warning:"AI 改写幅度过大或原句过短，已保留原文");
            return new(review.Text,original);
        }
        catch(Exception) when(!cancel.IsCancellationRequested)
        {
            return new(original,Warning:"未完成校对，已保留听写");
        }
    }
}
