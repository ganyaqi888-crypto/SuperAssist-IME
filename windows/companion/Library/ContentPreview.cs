using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

// Preview data is transient. The caller verifies local blobs or explicitly downloads
// the selected file. Never execute code, expand archives or navigate from a card.
internal sealed record ContentPreview(string Text="",BitmapSource? Image=null,byte[]? Peaks=null)
{
    internal static string Format(LibraryItem item)
    {
        if(item.Kind=="text")return "文字";
        if(item.Kind is "image" or "video")return item.KindName;
        return Path.GetExtension(item.Filename).ToLowerInvariant() switch {
            ".pdf"=>"PDF",".docx"=>"Word",".xlsx"=>"Excel",".pptx"=>"幻灯片",
            ".txt" or ".md" or ".log"=>"文本",".csv" or ".tsv"=>"表格",
            ".htm" or ".html"=>"网页",
            ".cs" or ".py" or ".js" or ".ts" or ".java" or ".c" or ".h" or ".cpp" or ".rs" or ".go" or
            ".kt" or ".sh" or ".ps1" or ".css" or ".sql" or ".json" or ".xml" or ".yaml" or ".yml"=>"代码",
            ".wav" or ".mp3" or ".flac" or ".m4a" or ".aac" or ".ogg"=>"音频",
            ".zip"=>"ZIP",_=>"文件"
        };
    }

    internal static async Task<ContentPreview> Read(string path,LibraryItem item,CancellationToken ct,string? renderer=null)
    {
        ct.ThrowIfCancellationRequested();
        string kind=Format(item);
        switch(kind)
        {
            case "图片": return new(Image:MediaPreview.Picture(path,448));
            case "视频": case "PDF": case "音频":
                if(kind=="视频")MediaPreview.Video(path);
                if(kind=="音频")CheckAudio(path);
                var bytes=await Render(path,kind=="PDF"?"1":kind=="视频"?"video":"audio",ct,renderer);
                if(kind=="音频")return new(Peaks:bytes);
                if(kind=="视频")
                {
                    int w=BitConverter.ToInt32(bytes,0),h=BitConverter.ToInt32(bytes,4);
                    if(w is <=0 or >448 || h is <=0 or >448 || bytes.Length!=8+w*h*4)throw new InvalidDataException();
                    var frame=BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,bytes[8..],w*4);
                    frame.Freeze();
                    return new(Image:frame);
                }
                using(var stream=new MemoryStream(bytes))
                {
                    var png=new BitmapImage();
                    png.BeginInit();png.CacheOption=BitmapCacheOption.OnLoad;png.StreamSource=stream;png.EndInit();
                    png.Freeze();
                    return new(Image:png);
                }
            case "Word": case "Excel": case "幻灯片":
                return new(OfficePreview.Read(path,item.Filename,ct));
            case "ZIP":
                using(var file=File.OpenRead(path))
                {
                    if(file.Length>32<<20)throw new InvalidDataException("ZIP 预览仅支持 32 MiB 以内的文件。");
                    using var zip=new ZipArchive(file,ZipArchiveMode.Read);
                    if(zip.Entries.Count>4096)throw new InvalidDataException("压缩包内条目超过 4096 个。");
                    var output=new StringBuilder($"ZIP · {zip.Entries.Count} 个条目\n");
                    foreach(var entry in zip.Entries.Take(80))
                    {
                        ct.ThrowIfCancellationRequested();
                        var name=entry.FullName;
                        output.AppendLine(name[..Math.Min(name.Length,240)].Replace('\r',' ').Replace('\n',' '));
                    }
                    if(zip.Entries.Count>80)output.AppendLine("仅显示前 80 项");
                    return new(output.ToString());
                }
            case "网页": case "代码": case "表格": case "文本":
                using(var reader=new StreamReader(path,Encoding.UTF8,true))
                {
                    var buffer=new char[item.Filename=="记事本-"+item.Id+".txt"?100000:32000];
                    string text=new(buffer,0,await reader.ReadBlockAsync(buffer,ct));
                    if(kind=="网页")
                    {
                        // A plain-text excerpt, not an HTML renderer.
                        text=Regex.Replace(text,@"<(script|style|head)\b[^>]*>.*?</\1\s*>"," ",
                            RegexOptions.IgnoreCase|RegexOptions.Singleline,TimeSpan.FromMilliseconds(150));
                        text=WebUtility.HtmlDecode(Regex.Replace(text,"<[^>]*>"," ",RegexOptions.NonBacktracking));
                        text=Regex.Replace(text,@"\s+"," ",RegexOptions.NonBacktracking);
                    }
                    return new(text.TrimEnd());
                }
            default:throw new InvalidDataException("该格式的内容预览待实现，可另存原件。");
        }
    }

    private static void CheckAudio(string path)
    {
        using var input=File.OpenRead(path);
        Span<byte> head=stackalloc byte[12];
        input.ReadExactly(head);
        if(!(head.StartsWith("RIFF"u8)&&head[8..].StartsWith("WAVE"u8) || head.StartsWith("ID3"u8) ||
            head.StartsWith("fLaC"u8) || head.StartsWith("OggS"u8) || head[4..].StartsWith("ftyp"u8) ||
            head[0]==255&&(head[1]&224)==224))
            throw new InvalidDataException("无法识别音频文件头。");
    }

    private static async Task<byte[]> Render(string path,string operation,CancellationToken ct,string? renderer)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var start=new ProcessStartInfo(renderer??Path.Combine(AppContext.BaseDirectory,"SuperAssistPageRenderer.exe"))
            {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,ArgumentList={path,operation,"-"}};
        using var job=Process.Start(start)??throw new InvalidDataException("无法启动预览组件。");
        try
        {
            using var output=new MemoryStream();
            var input=job.StandardOutput.BaseStream;
            var buffer=new byte[16384];
            int n;
            while((n=await input.ReadAsync(buffer,timeout.Token))>0)
            {
                if(output.Length+n>2<<20)throw new InvalidDataException("预览数据超出限制。");
                output.Write(buffer,0,n);
            }
            await job.WaitForExitAsync(timeout.Token);
            if(job.ExitCode!=0||output.Length==0)throw new InvalidDataException("无法生成预览，请检查文件或系统解码器。");
            return output.ToArray();
        }
        finally{if(!job.HasExited)try{job.Kill();}catch(InvalidOperationException){}}
    }
}
