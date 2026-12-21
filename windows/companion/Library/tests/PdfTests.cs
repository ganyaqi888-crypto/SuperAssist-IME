using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

internal static class PdfTests
{
    internal static async Task Test(string temp,string binary)
    {
        // The store names files by their digest, without an extension.
        string input=Path.Combine(temp,"synthetic");
        string[] objects=[
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 5 0 R >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 200] /Contents 6 0 R >>",
            Stream("1 0 0 rg 10 10 50 50 re f"),Stream("0 0 1 rg 10 10 50 50 re f")];
        string Stream(string drawing)=>$"<< /Length {drawing.Length} >>\nstream\n{drawing}\nendstream";
        var text=new StringBuilder("%PDF-1.4\n");
        var offsets=objects.Select((item,i)=>{
            var pos=text.Length;
            text.Append($"{i+1} 0 obj\n{item}\nendobj\n");
            return pos;
        }).ToArray();
        var start=text.Length;
        text.Append($"xref\n0 {objects.Length+1}\n0000000000 65535 f \n");
        foreach(var p in offsets)text.Append($"{p:0000000000} 00000 n \n");
        text.Append($"trailer\n<< /Size {objects.Length+1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
        await File.WriteAllTextAsync(input,text.ToString(),Encoding.ASCII);
        var preview=await SuperAssist.ContentPreview.Read(input,SuperAssist.LibraryItem.New("file","sample") with{Filename="sample.pdf"},CancellationToken.None,binary);
        if(preview.Image==null||preview.Image.PixelWidth>448||preview.Image.PixelHeight>=preview.Image.PixelWidth)throw new Exception("PDF tile preview failed");
        var original=await SuperAssist.LibraryPanel.ReadPage(input,2,CancellationToken.None,binary);
        string single=input+"-one.pdf";
        await File.WriteAllBytesAsync(single,SuperAssist.LibraryPanel.SinglePage(original.Image));
        var check=await SuperAssist.LibraryPanel.ReadPage(single,1,CancellationToken.None,binary);
        if(original.Count!=2||check.Count!=1||check.Image.PixelWidth>=check.Image.PixelHeight)throw new Exception("Single page roundtrip");
        for(int i=1;i<=3;i++)
        {
            string output=Path.Combine(temp,i+".png");
            using var renderer=Process.Start(new ProcessStartInfo(binary)
            {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,ArgumentList={input,i.ToString(),output}
            })!;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await renderer.WaitForExitAsync(timeout.Token);
            if(i==3)
            {
                if(renderer.ExitCode!=2||File.Exists(output))throw new Exception("Unexpected page accepted.");
                continue;
            }
            if(renderer.ExitCode!=0||(await renderer.StandardOutput.ReadToEndAsync()).Trim()!="2")
                throw new Exception("Unexpected PDF result "+renderer.ExitCode);
            using var png=File.OpenRead(output);
            var frame=new PngBitmapDecoder(png,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames.Single();
            if(frame.PixelWidth<=0||frame.PixelHeight<=0||(frame.PixelWidth>frame.PixelHeight)!=(i==1))throw new Exception("Wrong page.");
        }
        Console.WriteLine("PASS native Windows PDF two page orientations and out-of-range rejection.");
    }
}
