using System;
using System.IO;
using System.Linq;
using System.Windows.Input;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

internal sealed partial class MemoPanel
{
    static BitmapSource SampleImage(){
        var pixels=new byte[360*150*4];
        for(int i=0;i<pixels.Length;i+=4){
            int x=i/4%360,y=i/4/360;
            bool hill=y>108+23*Math.Sin(x/49d);
            bool sun=(x-260)*(x-260)+(y-52)*(y-52)<24*24;
            pixels[i]=(byte)(hill?125:sun?152:246-y/3);
            pixels[i+1]=(byte)(hill?114:sun?215:232-y/4);
            pixels[i+2]=(byte)(hill?21:sun?250:182+y/3);pixels[i+3]=255;
        }
        return BitmapSource.Create(360,150,96,96,PixelFormats.Bgra32,null,pixels,360*4);
    }
    internal static void TestMedia(string temp,string video){
        string store=Path.Combine(temp,"isolated-library");
        using var lib=new LibraryPanel(true,store);
        using var editor=new MemoPanel(lib,()=>null,true);
        var box=editor.body;
        var window=new Window{ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,
            Left=-25000,Top=-25000,Width=380,Height=680,Content=editor};
        editor.SetResourceReference(BackgroundProperty,"Surface");
        var loop=new DispatcherFrame();
        Exception? failure=null;
        async Task Wait(Func<bool> check,string step){
            for(int i=0;i<160;i++){
                if(check())return;
                await Task.Delay(50);
            }
            throw new InvalidDataException(step+" "+editor.status.Text);
        }
        async void Run(){
            try{
                editor.LoadBody("项目记录\r\n今天的素材\r\n后续安排");
                box.CaretPosition=((Paragraph)box.Document.Blocks.FirstBlock!.NextBlock!).ContentEnd;
                var data=new DataObject();
                var pixel=SampleImage();
                data.SetImage(pixel);box.ReadClipboard=()=>data;
                ApplicationCommands.Paste.Execute(null,box);
                await Wait(()=>!editor.importing&&Memo.MediaTag.Matches(box.Text).Count==1,"bitmap paste");
                data=new DataObject(DataFormats.FileDrop,new[]{video});
                ApplicationCommands.Paste.Execute(null,box);
                await Wait(()=>!editor.importing&&Memo.MediaTag.Matches(box.Text).Count==2,"MP4 paste");
                box.ReplaceSelection("下一步 · ");
                if(!box.Text.EndsWith("下一步 · 后续安排"))throw new Exception("wrong paste position "+box.Text.ReplaceLineEndings("|"));
                var m=Memo.Empty() with{Body=box.Text};
                await lib.FileNote(m);
                var saved=await lib.ReadNote((await lib.Notes()).Single());
                if(saved.Body!=m.Body)throw new Exception("store");
                editor.LoadBody(saved.Body);
                Border[] Cards()=>box.Document.Blocks.OfType<Paragraph>().SelectMany(p=>p.Inlines.OfType<InlineUIContainer>()).Select(c=>(Border)c.Child).ToArray();
                await Wait(()=>Cards() is [{Child:Image},{Child:StackPanel}],"media cards");
                await Task.Delay(300);
                if(Cards()[1].Child is Button err)throw new Exception(err.Content.ToString());
                var player=(StackPanel)Cards()[1].Child;
                var media=(MediaElement)player.Children[0];
                window.UpdateLayout();box.UpdateLayout();
                await Wait(()=>media.NaturalVideoWidth==320||Cards()[1].Child is Button,"video open");
                editor.status.Text="已存入资料库";editor.UpdateCount();editor.UpdateLayout();
                var capture=new RenderTargetBitmap(380,680,96,96,PixelFormats.Pbgra32);
                capture.Render(editor);
                using(var png=LibraryPanel.Encode(capture))File.WriteAllBytes(Path.Combine(temp,"media.png"),png.ToArray());
                if(Cards()[1].Child is Button why)throw new Exception(why.Content.ToString());
                var play=(Button)player.Children[1];
                play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>media.Position.TotalMilliseconds>=200,"video playback");
                play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var played=$"{media.NaturalVideoWidth}x{media.NaturalVideoHeight} at {media.Position.TotalMilliseconds} ms";
                editor.LoadBody("新笔记");
                await Wait(()=>editor.playingFiles.Count==0&&!Directory.EnumerateFiles(store,".memo-*.mp4",SearchOption.AllDirectories).Any(),"video release");
                string file=Path.Combine(temp,"sample.png");
                using(var png=LibraryPanel.Encode(pixel))File.WriteAllBytes(file,png.ToArray());
                editor.LoadBody("");
                await editor.Import([file,file],null);
                if(Cards().Length!=2||Memo.MediaTag.Matches(box.Text).Count!=2)throw new Exception("batch insertion");
                await Wait(()=>Cards().All(c=>c.Child is Image),"file photos");
                box.ReplaceSelection("最后");
                if(!box.Text.EndsWith("\r\n最后"))throw new Exception("last position");
                File.Delete(file);
                Console.WriteLine($"MEMO PASS paste/image/MP4/store/reopen/release {played}");
            }catch(Exception error){failure=error;}
            finally{loop.Continue=false;}
        }
        try{
            window.Show();box.Dispatcher.InvokeAsync(Run);Dispatcher.PushFrame(loop);
            if(failure!=null)throw failure;
        }finally{window.Close();if(Directory.Exists(store))Directory.Delete(store,true);}
    }
    // Only exercised by --studio-test, using memory data objects and an isolated store.
    internal void StressCaret(string temp){
        body.ApplyTemplate();body.Measure(new Size(330,400));body.Arrange(new Rect(0,0,330,400));
        var initial=body.Text;
        LoadBody(new string('文',50000));
        for(int i=0;i<500;i++){
            int at=i==0?50000:i*85;
            if(i>0)body.CaretPosition=((Run)((Paragraph)body.Document.Blocks.FirstBlock!).Inlines.FirstInline!).ContentStart.GetPositionAtOffset(at);
            body.ReplaceSelection("中");
            var caret=body.CaretPosition;
            pending=true;Capture();
            if(body.CaretPosition.CompareTo(caret)!=0||book.Draft.Body!=body.Text)
                throw new InvalidDataException("draft changed caret");
            if(body.Text.Length!=50001+i||body.Text[at]!='中'||!body.Selection.IsEmpty)
                throw new InvalidDataException("wrong insertion "+i);
        }
        LoadBody("");
        string sentence="";
        foreach(var part in new[]{"你好","你好","人类","d","🖊","继续"}){
            body.ReplaceSelection(part);sentence+=part;
            if(body.Text!=sentence)throw new InvalidDataException("jumped caret "+body.Text);
        }
        var text=new DataObject(DataFormats.UnicodeText,"追加");
        Paste(text);
        if(body.Text!=sentence+"追加")throw new InvalidDataException("paste text");
        var files=new DataObject(DataFormats.FileDrop,new[]{"a.png","b.MP4","c.bin"});
        if(MemoEditor.Decode(files).files.Length!=2)throw new InvalidDataException("file paste");
        var bmp=SampleImage();
        var image=new DataObject();image.SetImage(bmp);
        var decoded=MemoEditor.Decode(image).image;
        if(decoded?.IsFrozen!=true)throw new InvalidDataException("paste bitmap");
        using var stream=LibraryPanel.Encode(decoded);
        if(MemoEditor.Decode(new DataObject("PNG",stream)).image?.PixelWidth!=360)throw new InvalidDataException("paste PNG");
        stream.Position=0;
        string dir=Path.Combine(temp,"notes");
        var store=new LibraryStore(dir,false);
        var item=store.ImportAsync(stream,"test.png","",CancellationToken.None).GetAwaiter().GetResult();
        var preview=MediaPreview.Picture(store.Blob(item),960);
        if(preview.PixelWidth!=360)throw new InvalidDataException("saved picture");
        var video=LibraryItem.New("video","test.mp4");
        body.Media=(_,photo)=>photo?Photo(preview):new MediaElement();
        var a=$"【图片·{item.Id}】";var v=$"【视频·{video.Id}】";
        LoadBody("前后");
        body.CaretPosition=((Run)((Paragraph)body.Document.Blocks.FirstBlock!).Inlines.FirstInline!).ContentStart.GetPositionAtOffset(1);
        body.Embed([item,video]);
        var expected="前\r\n"+a+"\r\n"+v+"\r\n后";
        if(body.Text!=expected)throw new InvalidDataException("media position "+body.Text);
        if(!body.Undo()||body.Text!="前后")throw new InvalidDataException("undo media");
        body.Redo();
        if(body.Text!=expected)throw new InvalidDataException("redo media "+body.Text);
        var restored=(InlineUIContainer)((Paragraph)body.Document.Blocks.FirstBlock!.NextBlock!).Inlines.FirstInline!;
        if(restored.Child is not Grid {Children.Count:1} grid||grid.Children[0] is not Image)
            throw new InvalidDataException("redo missing visual");
        body.ReplaceSelection("接着写");
        if(body.Text!=expected.Insert(expected.Length-1,"接着写"))throw new InvalidDataException("media caret "+body.Text);
        for(int i=0;i<100;i++){
            string sample=i%2==0?expected:("文字"+a+"🌕"+v+"\r\n\r\n"+i);
            LoadBody(sample);
            if(body.Text!=sample||new TextRange(body.Document.ContentStart,body.Document.ContentEnd).Text.Contains(item.Id))
                throw new InvalidDataException("roundtrip "+i);
        }
        LoadBody(initial+"\r\n"+a+"\r\n会议后更新进度。");
        Directory.Delete(dir,true);
    }
}
