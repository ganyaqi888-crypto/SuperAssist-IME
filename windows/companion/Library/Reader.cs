using System;
using System.Windows.Threading;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;

namespace SuperAssist;

public sealed partial class LibraryPanel
{
    internal static LibraryItem[] Sorted(LibraryItem[] rows,int sort)=>sort switch{
        1=>rows.OrderBy(x=>x.Time).ToArray(),
        2=>rows.OrderBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase).ToArray(),
        3=>rows.OrderByDescending(x=>x.Title,StringComparer.CurrentCultureIgnoreCase).ToArray(),
        4=>rows.OrderBy(x=>x.Bytes).ToArray(),
        5=>rows.OrderByDescending(x=>x.Bytes).ToArray(),
        6=>rows.OrderBy(x=>x.Kind).ThenBy(x=>x.Title).ToArray(),
        _=>rows.OrderByDescending(x=>x.Time).ToArray()
    };
    Button Options(bool sort)
    {
        var b=new Button{Content=sort?"排序":"视图",Tag="text",MinHeight=26,Padding=new Thickness(4,1,4,1)};
        var menu=new ContextMenu{PlacementTarget=b,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
        b.ContextMenu=menu;b.Click+=(_,_)=>menu.IsOpen=true;
        string[] names=sort?["最新在前","最早在前","名称升序","名称降序","小文件在前","大文件在前","按类型排列"]
            :["大图预览","标准网格","小图网格","详细列表","紧凑列表"];
        (bool list,int zoom)[] layouts=[(false,3),(false,0),(false,-2),(true,1),(true,-2)];
        foreach(var i in Enumerable.Range(0,names.Length)){
            var option=MenuAction(names[i],()=>SetView(sort?view with{Sort=i}:view with{List=layouts[i].list,Zoom=layouts[i].zoom}));
            menu.Items.Add(option);
            menu.Opened+=(_,_)=>option.IsChecked=sort?view.Sort==i:(view.List,view.Zoom)==layouts[i];
        }
        return b;
    }

    readonly DockPanel reader=new(){Visibility=Visibility.Collapsed};
    readonly SemaphoreSlim pages=new(2);
    CancellationTokenSource? reading;
    void CloseReader()
    {
        reading?.Cancel();reading?.Dispose();reading=null;
        if(reader.Visibility==Visibility.Visible){reader.Children.Clear();reader.Visibility=Visibility.Collapsed;home.Visibility=Visibility.Visible;}
    }
    internal static async Task<(BitmapImage Image,int Count)> ReadPage(string source,int number,CancellationToken ct,string? binary=null)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var temp=Path.Combine(Path.GetTempPath(),LibraryItem.Uuid()+".png");
        try{
            ct.ThrowIfCancellationRequested();
            var start=new ProcessStartInfo(binary??Path.Combine(AppContext.BaseDirectory,"SuperAssistPageRenderer.exe"))
                {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,ArgumentList={source,number.ToString(System.Globalization.CultureInfo.InvariantCulture),temp}};
            using var job=Process.Start(start)??throw new InvalidDataException("无法启动 PDF 组件。");
            try{await job.WaitForExitAsync(timeout.Token);}
            catch(OperationCanceledException){if(!job.HasExited)job.Kill();await job.WaitForExitAsync();throw;}
            if(job.ExitCode!=0||!int.TryParse(await job.StandardOutput.ReadToEndAsync(ct),out int count)||count<number)
                throw new InvalidDataException(job.ExitCode==2?"页码超过文档范围。":"无法读取 PDF，请检查文件是否损坏或加密。");
            using var file=File.OpenRead(temp);
            var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=file;image.EndInit();image.Freeze();
            return (image,count);
        }finally{File.Delete(temp);}
    }

    // Build a standalone, image-only page. Never attach the original multi-page file.
    internal static byte[] SinglePage(BitmapSource image)
    {
        var jpg=new JpegBitmapEncoder{QualityLevel=96};
        jpg.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(image,PixelFormats.Bgr24,null,0)));
        using var pixels=new MemoryStream();jpg.Save(pixels);
        int w=image.PixelWidth,h=image.PixelHeight;
        using var pdf=new MemoryStream();
        void Write(string value)=>pdf.Write(Encoding.ASCII.GetBytes(value));
        var offsets=new long[6];
        void Obj(int i,string data){offsets[i]=pdf.Position;Write($"{i} 0 obj\n{data}");}
        Write("%PDF-1.4\n");
        Obj(1,"<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2,"<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        Obj(3,$"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Resources << /XObject << /Im 4 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        Obj(4,$"<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {pixels.Length} >>\nstream\n");
        pixels.WriteTo(pdf);Write("\nendstream\nendobj\n");
        string draw=$"q {w} 0 0 {h} 0 0 cm /Im Do Q\n";
        Obj(5,$"<< /Length {draw.Length} >>\nstream\n{draw}endstream\nendobj\n");
        long start=pdf.Position;Write("xref\n0 6\n0000000000 65535 f \n");
        foreach(long n in offsets.Skip(1))Write($"{n:0000000000} 00000 n \n");
        Write($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
        return pdf.ToArray();
    }
    void CopyPageImage(BitmapSource image,int n)
    {
        var data=new DataObject();data.SetImage(image);CopyFromLibrary(data);status.Text=$"已复制第 {n} 页图片。";
    }
    void CopyPageFile(LibraryItem item,BitmapSource image,int n)
    {
        string path=Path.Combine(DavAccount.Home,"exports",item.Hash,$"{Path.GetFileNameWithoutExtension(item.SafeName())}-第{n}页.pdf");
        _=Run(async ct=>{
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp=path+"."+LibraryItem.Uuid();
            try{await File.WriteAllBytesAsync(tmp,SinglePage(image),ct);File.Move(tmp,path,true);}
            finally{File.Delete(tmp);}
        },false,()=>{var d=new DataObject();d.SetFileDropList(new(){path});CopyFromLibrary(d);status.Text=$"已复制第 {n} 页单页 PDF，可直接粘贴。";},activity:"正在生成单页…");
    }

    void OpenReader(string path,LibraryItem item,int initial,BitmapImage first,int count)
    {
        CloseReader();
        var token=(reading=new()).Token;
        var list=new PageList{BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
        ScrollViewer.SetCanContentScroll(list,true);
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Auto);
        VirtualizingPanel.SetIsVirtualizing(list,true);
        VirtualizingPanel.SetScrollUnit(list,ScrollUnit.Pixel);
        VirtualizingPanel.SetCacheLength(list,new VirtualizationCacheLength(.4));
        var go=new TextBox{Width=48,Text=initial.ToString(),Padding=new Thickness(4),MaxLength=7};
        Tip(go,"输入页码后按回车跳转");
        var zoom=new ComboBox{ItemsSource=new[]{"适宽","125%","150%","200%"},SelectedIndex=0,Width=88};
        Tip(zoom,"缩放页面");
        var close=Button("返回",()=>{HidePreview();ShowPage(home);status.Text="";});
        var row=Row(close,go,Note("/ "+count),zoom);
        DockTo(reader,row,Dock.Top);reader.Children.Add(list);
        double WidthForPage()=>Math.Max(140,list.ActualWidth-46)*new[]{1,1.25,1.5,2}[Math.Max(0,zoom.SelectedIndex)];
        void Resize(){
            foreach(var pane in list.Realized){
                pane.Width=WidthForPage();
                if(pane.Child is not Image)pane.Height=pane.Width*first.PixelHeight/first.PixelWidth;
            }
        }
        list.SizeChanged+=(_,_)=>Resize();zoom.SelectionChanged+=(_,_)=>Resize();
        list.PreviewMouseWheel+=(_,e)=>{if(Keyboard.Modifiers==ModifierKeys.Control){zoom.SelectedIndex=Math.Clamp(zoom.SelectedIndex+Math.Sign(e.Delta),0,3);e.Handled=true;}};
        go.KeyDown+=(_,e)=>{
            if(e.Key!=Key.Enter)return;e.Handled=true;
            if(!int.TryParse(go.Text,out var n)||n<1||n>count){status.Text=$"请输入 1 到 {count} 的页码";return;}
            status.Text="";list.SelectedIndex=n-1;list.ScrollIntoView(n);list.Focus();
        };
        list.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,e)=>{
            if(go.IsKeyboardFocusWithin)return;
            var current=list.Realized.Where(b=>b.TranslatePoint(new Point(),list).Y+b.ActualHeight>24).OrderBy(b=>b.TranslatePoint(new Point(),list).Y).FirstOrDefault();
            if(current!=null)go.Text=current.Tag.ToString();
        }));
        list.Render=async (pane,n,ct)=>{
            pane.Width=WidthForPage();pane.Height=pane.Width*first.PixelHeight/first.PixelWidth;
            pane.Child=Note($"第 {n} 页 · 加载中…");
            try{
                BitmapImage image=first;
                if(n!=initial){
                    await pages.WaitAsync(ct);
                    try{image=(await Task.Run(()=>ReadPage(path,n,ct),ct)).Image;}
                    finally{pages.Release();}
                }
                if(ct.IsCancellationRequested)return;
                pane.Height=double.NaN;pane.Child=new Image{Source=image,Stretch=Stretch.Uniform};
                var menu=new ContextMenu();
                void Add(string label,Action action){
                    var m=new MenuItem{Header=label};
                    m.Click+=(_,_)=>{if(!token.IsCancellationRequested&&!busy)TryAction(action);};
                    menu.Items.Add(m);
                }
                Add($"复制第 {n} 页为单页 PDF",()=>CopyPageFile(item,image,n));
                Add($"复制第 {n} 页为图片",()=>CopyPageImage(image,n));
                pane.ContextMenu=menu;
            }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
            catch{if(!ct.IsCancellationRequested)pane.Child=Note($"第 {n} 页读取失败，请重新打开。");}
        };
        list.Stop=token;
        home.Visibility=Visibility.Collapsed;reader.Visibility=Visibility.Visible;
        status.Text="右键页面可复制单页 PDF 或图片";
        list.ItemsSource=Enumerable.Range(1,count).ToArray();
        list.SelectedIndex=initial-1;
        list.Dispatcher.InvokeAsync(()=>{if(!token.IsCancellationRequested)list.ScrollIntoView(initial);},DispatcherPriority.Loaded);
    }
    sealed class PageList:ListBox
    {
        internal CancellationToken Stop;
        internal Action<Border,int,CancellationToken> Render=null!;
        internal readonly System.Collections.Generic.HashSet<Border> Realized=new();
        protected override void PrepareContainerForItemOverride(DependencyObject element,object item)
        {
            base.PrepareContainerForItemOverride(element,item);
            var box=(ListBoxItem)element;
            var source=CancellationTokenSource.CreateLinkedTokenSource(Stop);
            var pane=new Border{Tag=item,Background=Brushes.White,Margin=new Thickness(0,3,0,6)};
            box.Tag=source;box.Content=pane;box.Padding=new Thickness(0);
            Realized.Add(pane);Render(pane,(int)item,source.Token);
        }
        protected override void ClearContainerForItemOverride(DependencyObject element,object item)
        {
            var box=(ListBoxItem)element;
            if(box.Tag is CancellationTokenSource source){source.Cancel();source.Dispose();}
            if(box.Content is Border pane)Realized.Remove(pane);
            box.Tag=null;box.ClearValue(ContentControl.ContentProperty);
            base.ClearContainerForItemOverride(element,item);
        }
    }
}