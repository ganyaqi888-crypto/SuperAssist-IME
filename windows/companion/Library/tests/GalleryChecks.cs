using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SuperAssist;

internal static class GalleryChecks
{
    private const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
    private static T Field<T>(LibraryPanel view,string key)=>(T)typeof(LibraryPanel).GetField(key,Private)!.GetValue(view)!;
    private static void Call(LibraryPanel view,string key,params object[] args)=>typeof(LibraryPanel).GetMethod(key,Private)!.Invoke(view,args);
    private static void Require(bool ok,string message){if(!ok)throw new Exception(message);}
    public static void Run()
    {
        Exception? failure=null;
        var thread=new Thread(()=>{
            try
            {
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                if(!SystemParameters.HighContrast)
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/LibraryChecks;component/Studio.xaml",UriKind.Relative)});
                using var view=new LibraryPanel(true){FontSize=14,Background=SystemColors.WindowBrush,FontFamily=new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI")};
                void Layout(string name,int width=365,int height=320,double scale=1)
                {
                    VisualTreeHelper.SetRootDpi(view,new DpiScale(scale,scale));
                    var bounds=new Size(width,height);
                    view.Measure(bounds);view.Arrange(new Rect(bounds));view.UpdateLayout();
                    if(Environment.GetEnvironmentVariable("SUPERASSIST_PREVIEW")!="1")return;
                    var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width*scale),(int)Math.Ceiling(height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
                    bitmap.Render(view);
                    using var file=File.Create(Path.Combine(AppContext.BaseDirectory,name+".png"));
                    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));encoder.Save(file);
                }
                foreach(var state in new[]{"empty","data","list","loading","error","settings"})
                {
                    view.PreviewState(state);Layout(state);
                }
                view.PreviewState("data");Layout("wide",812,570);Layout("small");
                foreach(double scale in new[]{1d,1.25,1.5,1.75,2})
                    Layout("scale-"+(int)(100*scale),365,320,scale);
                view.SetResourceReference(Control.BackgroundProperty,"Surface");
                view.SetResourceReference(Control.ForegroundProperty,"Ink");
                if(!SystemParameters.HighContrast)
                {
                    var tones=new[]{("Surface","#282828"),("Subtle","#2D2D2D"),("Ink","#FFFFFF"),("Secondary","#C5C5C5"),
                        ("Edge","#505050"),("Accent","#60CDFF"),("OnAccent","#001F2C")};
                    foreach(var (key,color) in tones)view.Resources[key]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
                    Layout("night");
                    Require(((SolidColorBrush)view.Background).Color.R==40,"Dark theme surface");
                    foreach(var (key,_) in tones)view.Resources.Remove(key);
                }
                var list=Field<ListBox>(view,"items");
                Require((int)list.GetValue(GalleryPanel.ColumnsProperty)==2,"Expected two columns");
                var data=Enumerable.Range(0,5000).Select(i=>LibraryItem.New("text",$"示例 {i}",text:"演示正文") with{Time=5000-i}).ToArray();
                Require(LibraryPanel.Sorted(data,1).SequenceEqual(data.Reverse()),"oldest first");
                Require(LibraryPanel.Sorted(data,0).SequenceEqual(data),"newest first");
                typeof(LibraryPanel).GetField("heads",Private)!.SetValue(view,data);
                Call(view,"Groups");Layout("many");
                Require(list.ItemContainerGenerator.ContainerFromIndex(0)!=null&&list.ItemContainerGenerator.ContainerFromIndex(100)==null,"Realization bounds");
                list.ScrollIntoView(data[^1]);Layout("last");
                Require(list.ItemContainerGenerator.ContainerFromIndex(0)==null&&list.ItemContainerGenerator.ContainerFromIndex(4999)!=null,"End navigation");
                Call(view,"Zoom",2);Layout("zoom");
                Require(list.ItemContainerGenerator.ContainerFromIndex(4999)!=null,"Zoom lost visible records");
                list.ScrollIntoView(data[0]);Layout("start");
                Call(view,"FocusItem",10);Layout("keyboard");
                Require(list.SelectedIndex==10&&list.ItemContainerGenerator.ContainerFromIndex(10)!=null,"Keyboard navigation");
                var random=new Random(72);
                for(int i=0;i<80;i++)
                {
                    int target=random.Next(data.Length);
                    if(i%7==0)Call(view,"SetView",new LibraryPanel.ViewChoice(i%2==0,random.Next(-2,4)),false);
                    list.UpdateLayout();Call(view,"FocusItem",target);
                    Require(list.ItemContainerGenerator.ContainerFromIndex(target) is ListBoxItem row&&
                        row.DataContext is LibraryItem loaded&&loaded.Revision==data[target].Revision,"Recycled wrong revision");
                }
                Call(view,"SetView",new LibraryPanel.ViewChoice(),false);list.UpdateLayout();
                var pdf=LibraryItem.New("file","PDF 演示") with{Filename="sample.pdf",Hash=new string('a',64),Bytes=512};
                typeof(LibraryPanel).GetField("heads",Private)!.SetValue(view,new[]{pdf});
                Call(view,"Groups");list.SelectedIndex=0;Call(view,"UpdateSelection");Layout("pdf");
                Require(Field<WrapPanel>(view,"actions").ActualHeight<56,"PDF actions should fit in a row");
                using var memory=new MemoryStream();
                var png=new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(20,30,96,96,PixelFormats.Gray8,null,new byte[600],20)));
                png.Save(memory);memory.Position=0;
                var first=new BitmapImage();first.BeginInit();first.CacheOption=BitmapCacheOption.OnLoad;first.StreamSource=memory;first.EndInit();
                Call(view,"OpenReader","",pdf,1,first,1);Layout("reader");
                var pages=Field<DockPanel>(view,"reader").Children.OfType<ListBox>().Single();
                Require(pages.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem {Content:Border {Child:Image,ContextMenu:{Items.Count:2}}},"PDF page menu");
                Call(view,"HidePreview");
                list.SelectedIndex=-1;Call(view,"UpdateSelection");
                Call(view,"OpenEditor",false,true);Layout("category");
                Call(view,"OpenEditor",false,false);Layout("editor");
                Console.WriteLine("PASS offline library states, resize, 5000 items, recycling and zoom.");
            }
            catch(Exception e){failure=e;}
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        if(failure!=null)throw new Exception(failure.ToString());
    }

    internal static async Task Content(string temp,string? binary)
    {
        var file=Path.Combine(temp,"blob");
        var item=LibraryItem.New("file","sample");
        Task<ContentPreview> Preview(string ext)=>ContentPreview.Read(file,item with{Filename="test."+ext},CancellationToken.None,binary);
        File.WriteAllText(file,"<head>ignored</head><h1>sample</h1><script>alert(1)</script>ok");
        var html=await Preview("html");
        Require(html.Text.Contains("sample")&&!html.Text.Contains("alert"),"HTML preview");
        Require((await Preview("cs")).Text.Contains("<h1>"),"Source preview");
        using(var zip=ZipFile.Open(file+"-zip",ZipArchiveMode.Create)){zip.CreateEntry("../skip.txt");zip.CreateEntry("plans/sample.pdf");}
        File.Copy(file+"-zip",file,true);
        Require((await Preview("zip")).Text.Contains("plans/sample.pdf")&&!File.Exists(Path.Combine(temp,"skip.txt")),"ZIP preview");
        File.WriteAllText(file,"{\"List\":true,\"Zoom\":2}");
        Require(LibraryPanel.ReadView(file)==new LibraryPanel.ViewChoice(true,2),"Remember view");
        File.WriteAllText(file,"{\"List\":true,\"Zoom\":999}");
        Require(LibraryPanel.ReadView(file)==new LibraryPanel.ViewChoice(),"Reject bad preferences");
        if(binary!=null)
        {
            using(var w=new BinaryWriter(File.Create(file)))
            {
                w.Write("RIFF"u8);w.Write(16036);w.Write("WAVEfmt "u8);w.Write(16);w.Write((short)1);w.Write((short)1);
                w.Write(8000);w.Write(16000);w.Write((short)2);w.Write((short)16);w.Write("data"u8);w.Write(16000);
                for(int i=0;i<8000;i++)w.Write((short)(Math.Sin(i*0.2)*16000));
            }
            var audio=await Preview("wav");
            Require(audio.Peaks is {Length:>20}&&audio.Peaks.Max()>50,"PCM waveform");
            WriteAvi(file);
            var video=await ContentPreview.Read(file,item with{Kind="video",Filename="sample.avi"},CancellationToken.None,binary);
            Require(video.Image is {PixelWidth:64,PixelHeight:48},"AVI frame size");
            byte[] pixel=new byte[4];
            video.Image!.CopyPixels(new Int32Rect(0,0,1,1),pixel,4,0);
            Require(pixel[2]>200&&pixel[0]<20,"AVI frame color");
        }
        Console.WriteLine("PASS HTML, source, ZIP, preferences and optional PCM/AVI preview.");
    }
    private static void WriteAvi(string file)
    {
        using var w=new BinaryWriter(File.Create(file));
        const int width=64,height=48,frame=width*height*3;
        void Chunk(string tag,Action write)
        {
            w.Write(System.Text.Encoding.ASCII.GetBytes(tag));long start=w.BaseStream.Position;
            w.Write(0);write();long stop=w.BaseStream.Position;
            w.BaseStream.Position=start;w.Write((int)(stop-start-4));w.BaseStream.Position=stop;
        }
        void Words(params int[] values){foreach(int value in values)w.Write(value);}
        Chunk("RIFF",()=>{
            w.Write("AVI "u8);
            Chunk("LIST",()=>{
                w.Write("hdrl"u8);
                Chunk("avih",()=>Words(100000,frame*10,0,16,10,0,1,frame,width,height,0,0,0,0));
                Chunk("LIST",()=>{
                    w.Write("strl"u8);
                    Chunk("strh",()=>{w.Write("vidsDIB "u8);Words(0,0,0,1,10,0,10,frame,-1,0,0,width|(height<<16));});
                    Chunk("strf",()=>Words(40,width,height,1|(24<<16),0,frame,0,0,0,0));
                });
            });
            Chunk("LIST",()=>{
                w.Write("movi"u8);
                byte[] red=new byte[frame];
                for(int j=2;j<frame;j+=3)red[j]=255;
                for(int i=0;i<10;i++)Chunk("00db",()=>w.Write(red));
            });
            Chunk("idx1",()=>{for(int i=0;i<10;i++){w.Write("00db"u8);Words(16,4+i*(8+frame),frame);}});
        });
    }
}
