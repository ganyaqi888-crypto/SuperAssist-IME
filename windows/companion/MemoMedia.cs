using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace SuperAssist;

internal sealed partial class MemoPanel
{
    bool importing;
    readonly Dictionary<MediaElement,string> playingFiles=new();
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLinkW(string name,string existing,IntPtr security);
    // The local library stores blobs by hash. WMP requires a filename suffix
    // even for an MP4 whose ftyp is valid. Link, never duplicate the video.
    void OpenVideo(MediaElement media,Uri file){
        if(playingFiles.ContainsKey(media))return;
        var alias=Path.Combine(Path.GetDirectoryName(file.LocalPath)!,".memo-"+Guid.NewGuid().ToString("N")+".mp4");
        if(!CreateHardLinkW(alias,file.LocalPath,IntPtr.Zero))throw new IOException("无法载入视频");
        playingFiles.Add(media,alias);
        try{media.Source=new Uri(alias);}catch{CloseVideo(media);throw;}
    }
    void CloseVideo(MediaElement media){
        media.Close();
        if(!playingFiles.Remove(media,out var file))return;
        try{File.Delete(file);}
        catch(IOException){_=RetryDelete(file);}
        catch(UnauthorizedAccessException){}
    }
    static async Task RetryDelete(string file){
        for(int n=0;n<3;n++){
            await Task.Delay(500).ConfigureAwait(false);
            try{File.Delete(file);return;}catch(IOException){}catch(UnauthorizedAccessException){return;}
        }
    }
    void Attach(){
        if(importing||body.IsReadOnly)return;
        var dialog=new OpenFileDialog{Filter="图片或视频|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.mp4",Multiselect=true};
        if(dialog.ShowDialog(Window.GetWindow(this))==true)_=Import(dialog.FileNames,null);
    }
    void Paste(IDataObject data){
        if(importing||body.IsReadOnly||disposed)return;
        try{
            var (files,image,text)=MemoEditor.Decode(data);
            if(files.Length>0||image!=null)_=Import(files,image);
            else if(text!=null)body.ReplaceSelection(Memo.Plain(text));
            else status.Text="请复制图片、视频文件或文字";
        }catch{status.Text="粘贴失败，请试试插图/视频";}
    }
    async Task Import(string[] files,BitmapSource? image){
        var start=body.Selection.Start;var end=body.Selection.End;
        var original=book.Draft.Id;
        importing=true;main.IsEnabled=false;
        status.Text="正在插入…";
        var items=new List<LibraryItem>();
        try{
            if(image!=null)items.Add(await library.AttachNote(image));
            foreach(var file in files){
                if(disposed)return;
                try{
                    if(!MemoEditor.Supported(file)||!Path.IsPathFullyQualified(file)||new Uri(file).IsUnc)continue;
                    items.Add(await library.AttachNote(file));
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
            if(disposed||book.Draft.Id!=original)return;
            body.Selection.Select(start,end);
            body.Embed(items.ToArray());
            if(items.Count==0)status.Text="插入失败，请检查文件格式与空间";
            else if(items.Count<files.Length)status.Text=$"已插入 {items.Count} 项，部分文件无法读取";
            if(items.Count>0&&!IsVisible)Flush();
        }catch{status.Text="插入失败，请检查文件或空间";}
        finally{
            importing=false;main.IsEnabled=true;
            if(!disposed&&IsVisible&&Window.GetWindow(this)?.IsActive==true)body.Focus();
        }
    }
    FrameworkElement MediaCard(string id,bool image){
        var host=new Border{CornerRadius=new CornerRadius(8),Padding=new Thickness(2),Margin=new Thickness(0,5,0,5)};
        host.SetResourceReference(BackgroundProperty,"Subtle");
        host.SetBinding(WidthProperty,new Binding(nameof(ActualWidth)){Source=body,Converter=new CardWidth()});
        var note=new TextBlock{Text=image?"载入图片…":"载入视频…",FontSize=12,Margin=new Thickness(8)};
        host.Child=note;
        int serial=0;
        MediaElement? player=null;
        bool ready=false,busy=false;
        void Release(){
            ++serial;busy=false;
            if(player!=null){
                ready=false;var old=player;player=null;
                CloseVideo(old);host.Child=note;
            }
        }
        async void Show(){
            if(!host.IsVisible||disposed||ready||busy)return;
            busy=true;
            int request=++serial;
            try{
                var (item,file)=await library.NoteMedia(id);
                if(request!=serial||disposed||!host.IsVisible)return;
                if(image!=(item.Kind=="image"))throw new InvalidDataException();
                if(image){
                    var bitmap=await Task.Run(()=>MediaPreview.Picture(file,960));
                    if(request!=serial||disposed||!host.IsVisible)return;
                    host.Child=Photo(bitmap);
                }else{
                    var source=await Task.Run(()=>MediaPreview.Video(file));
                    if(request!=serial||disposed||!host.IsVisible)return;
                    var media=new MediaElement{LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Manual,
                        ScrubbingEnabled=true,Stretch=Stretch.Uniform,MaxHeight=320,MinHeight=100};
                    player=media;
                    var stack=new StackPanel();stack.Children.Add(media);
                    bool playing=false;
                    var play=B("播放视频",()=>{});
                    void Pause(){media.Pause();playing=false;play.Content="播放视频";}
                    play.Click+=(_,_)=>{
                        if(playing)Pause();
                        else{media.Play();playing=true;play.Content="暂停";}
                    };
                    media.MediaEnded+=(_,_)=>{Pause();media.Position=TimeSpan.Zero;};
                    media.MediaFailed+=(_,_)=>{if(request==serial){Release();Retry("视频无法解码");}};
                    stack.Children.Add(play);host.Child=stack;
                    media.IsMuted=true;
                    media.MediaOpened+=(_,_)=>{
                        if(request!=serial)return;
                        if(!playing){media.Pause();media.Position=TimeSpan.Zero;}
                        media.IsMuted=false;
                    };
                    media.Loaded+=(_,_)=>{
                        if(request!=serial||playingFiles.ContainsKey(media))return;
                        try{OpenVideo(media,source);media.Play();}
                        catch{Release();Retry("无法打开视频");}
                    };
                }
                ready=true;
            }catch{if(request==serial)Retry(image?"图片暂不可用":"视频暂不可用");}
            finally{if(request==serial)busy=false;}
        }
        void Retry(string label){
            ready=false;busy=false;
            host.Child=B(label+" · 重试",()=>{host.Child=note;Show();});
        }
        // RichTextBox can briefly detach its inline visuals on each reflow.
        // Allow the current layout pass to finish before releasing a player.
        void Check(){
            if(host.IsVisible&&host.IsLoaded)Show();
            else Dispatcher.InvokeAsync(()=>{
                if(!host.IsVisible||!host.IsLoaded||disposed)Release();
            },System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
        host.IsVisibleChanged+=(_,_)=>Check();
        host.Loaded+=(_,_)=>Check();
        host.Unloaded+=(_,_)=>Check();
        return host;
    }
    static Image Photo(BitmapSource bitmap)=>new(){Source=bitmap,Stretch=Stretch.Uniform,MaxHeight=440};
    sealed class CardWidth:IValueConverter{
        public object Convert(object value,Type t,object arg,System.Globalization.CultureInfo culture)=>
            Math.Clamp((double)value-46,80,840);
        public object ConvertBack(object value,Type t,object arg,System.Globalization.CultureInfo culture)=>Binding.DoNothing;
    }
}
