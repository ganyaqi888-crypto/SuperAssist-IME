using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SuperAssist;

public sealed partial class LibraryPanel
{
    internal sealed record ViewChoice(bool List=false,int Zoom=0,int Sort=0);
    private ViewChoice view=new();
    private readonly Button viewSwitch=new(){Tag="icon",MinHeight=28};
    private readonly DispatcherTimer saveView=new(){Interval=TimeSpan.FromMilliseconds(350)};
    private static string ViewPath=>Path.Combine(DavAccount.Home,"library-view.json");
    private readonly SemaphoreSlim decoding=new(2);
    private readonly Dictionary<(int Library,string Revision,string Hash),ContentPreview> cache=new();
    private void RememberPreview(LibraryItem item,ContentPreview content)
    {
        if(cache.Count>=32)cache.Remove(cache.Keys.First());
        cache[(mode,item.Revision,item.Hash)]=content;
    }
    private int days;
    private readonly TextBlock period=Label("");
    private static readonly string[] TextCategories=["常用话术","笔记","文案","知识资料","AI 提示词","翻译内容","客户沟通","工作记录","其他文本"];

    private static TextBlock Glyph(string value,int size=16)
    {
        var icon=Label(value);
        icon.FontSize=size;
        icon.TextWrapping=TextWrapping.NoWrap;
        icon.FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        if(!SystemParameters.HighContrast)icon.SetResourceReference(FontFamilyProperty,"SymbolFont");
        return icon;
    }
    private static TextBlock Note(string value)
    {
        var note=Label(value);
        note.FontSize=12;
        Tone(note,"Secondary");
        return note;
    }
    private static void Tone(TextBlock element,string resource)
    {
        if(!SystemParameters.HighContrast)element.SetResourceReference(ForegroundProperty,resource);
    }
    private static void Tip(FrameworkElement element,string text)
    {
        element.ToolTip=text;
        AutomationProperties.SetName(element,text);
    }
    internal static ViewChoice ReadView(string path)
    {
        try
        {
            if(File.Exists(path)&&new FileInfo(path).Length<=512&&
               JsonSerializer.Deserialize<ViewChoice>(File.ReadAllText(path)) is {Zoom:>=-2 and <=3,Sort:>=0 and <=6} saved)return saved;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){}
        return new();
    }
    private void PersistView()
    {
        saveView.Stop();
        if(demo)return;
        try
        {
            Directory.CreateDirectory(DavAccount.Home);
            File.WriteAllText(ViewPath,JsonSerializer.Serialize(view));
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){status.Text="视图偏好未保存，请检查本机目录权限。";}
    }
    private void ConfigureGallery()
    {
        if(!demo)view=ReadView(ViewPath);
        saveView.Tick+=(_,_)=>PersistView();
        items.Owner=this;
        items.ItemsPanel=new ItemsPanelTemplate(new FrameworkElementFactory(typeof(GalleryPanel)));
        items.Padding=new Thickness(0);
        ScrollViewer.SetCanContentScroll(items,true);
        ScrollViewer.SetHorizontalScrollBarVisibility(items,ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(items,ScrollBarVisibility.Auto);
        VirtualizingPanel.SetIsVirtualizing(items,true);
        VirtualizingPanel.SetVirtualizationMode(items,VirtualizationMode.Recycling);
        viewSwitch.Click+=(_,_)=>SetView(view with{List=!view.List});
        items.PreviewMouseWheel+=(_,e)=>{
            if(Keyboard.Modifiers!=ModifierKeys.Control||e.Delta==0)return;
            Zoom(Math.Sign(e.Delta));e.Handled=true;
        };
        items.PreviewKeyDown+=(_,e)=>{
            if(Keyboard.Modifiers!=ModifierKeys.None||items.Items.Count==0)return;
            int columns=(int)items.GetValue(GalleryPanel.ColumnsProperty);
            int index=Math.Max(0,items.SelectedIndex);
            int next=e.Key switch{
                Key.Up=>index-columns,Key.Down=>index+columns,Key.Left=>index-1,Key.Right=>index+1,
                Key.Home=>0,Key.End=>items.Items.Count-1,
                Key.PageDown or Key.PageUp=>index+(e.Key==Key.PageDown?1:-1)*columns*
                    Math.Max(1,(int)(items.ActualHeight/(double)items.GetValue(GalleryPanel.PitchProperty))),
                _=>int.MinValue};
            if(next==int.MinValue)return;
            FocusItem(next);e.Handled=true;
        };
        items.SizeChanged+=(_,_)=>SizeTiles();
        SetView(view,false);
    }
    private void FocusItem(int index)
    {
        items.SelectedIndex=Math.Clamp(index,0,items.Items.Count-1);
        items.ScrollIntoView(items.SelectedItem);items.UpdateLayout();
        (items.ItemContainerGenerator.ContainerFromIndex(items.SelectedIndex) as ListBoxItem)?.Focus();
    }
    private void Zoom(int change)=>SetView(view with{Zoom=Math.Clamp(view.Zoom+change,-2,3)});
    private void SizeTiles()
    {
        int width=164+view.Zoom*28;
        int columns=view.List?1:Math.Clamp((int)((items.ActualWidth-16)/width),1,8);
        if(!view.List&&view.Zoom==0&&items.ActualWidth>=304)columns=Math.Max(2,columns);
        items.SetValue(GalleryPanel.ColumnsProperty,columns);
        items.SetValue(GalleryPanel.PitchProperty,view.List?76d+view.Zoom*12:168d+view.Zoom*24);
    }
    private void SetView(ViewChoice next,bool rememberChoice=true)
    {
        if(view==next&&rememberChoice)return;
        bool resort=next.Sort!=view.Sort;
        view=next;
        if(resort)ShowRows();
        viewSwitch.Content=Glyph(view.List?"\uE80A":"\uE8FD");
        Tip(viewSwitch,view.List?"切换为网格视图":"切换为列表视图");
        SizeTiles();
        items.UpdateTiles();
        if(items.SelectedIndex>=0&&items.ItemContainerGenerator.ContainerFromIndex(items.SelectedIndex)!=null)
            items.ScrollIntoView(items.SelectedItem);
        if(rememberChoice&&!demo){saveView.Stop();saveView.Start();}
    }

    private sealed class GalleryList : ListBox
    {
        internal LibraryPanel Owner=null!;
        private readonly HashSet<Tile> active=[];
        protected override void PrepareContainerForItemOverride(DependencyObject element,object item)
        {
            base.PrepareContainerForItemOverride(element,item);
            if(element is not ListBoxItem row||item is not LibraryItem entry)return;
            row.Padding=new Thickness(2);
            row.Margin=new Thickness(2);
            row.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            row.VerticalContentAlignment=VerticalAlignment.Stretch;
            var tile=row.Tag as Tile??new Tile(Owner);
            row.Tag=row.Content=tile;
            active.Add(tile);
            string name=entry.Filename.Length>0&&entry.Filename!=entry.Title?entry.Title+" · "+entry.Filename:entry.Title;
            Tip(row,$"{name} · {ContentPreview.Format(entry)} · {DateLabel(entry.Time,true)}");
            tile.Bind(entry);
        }
        protected override void ClearContainerForItemOverride(DependencyObject element,object item)
        {
            if(element is ListBoxItem {Tag:Tile tile} row)
            {
                tile.Detach();active.Remove(tile);row.Content=null;
            }
            base.ClearContainerForItemOverride(element,item);
        }
        internal void UpdateTiles()
        {
            foreach(var tile in active.ToArray())tile.Layout();
        }
    }
    private static string DateLabel(long time,bool full=false)=>
        time is <=0 or >253402300799999?"时间未知":DateTimeOffset.FromUnixTimeMilliseconds(time).ToLocalTime()
            .ToString(full?"yyyy-MM-dd HH:mm":"MM/dd");

    private sealed class Tile : Grid
    {
        private readonly LibraryPanel owner;
        private readonly TextBlock title=Note(""),date=Note(""),snippet=Label("");
        private readonly Image image=new(){Stretch=Stretch.UniformToFill};
        private readonly Border canvas=new(){ClipToBounds=true};
        private readonly Grid previewArea=new(){ClipToBounds=true};
        private readonly DockPanel caption=new();
        private CancellationTokenSource? reading;
        private LibraryItem? entry;
        private ContentPreview? data;
        private bool missing;
        internal Tile(LibraryPanel owner)
        {
            this.owner=owner;
            ClipToBounds=true;
            RowDefinitions.Add(new());RowDefinitions.Add(new(){Height=GridLength.Auto});
            ColumnDefinitions.Add(new());ColumnDefinitions.Add(new());
            title.TextWrapping=date.TextWrapping=TextWrapping.NoWrap;
            title.TextTrimming=TextTrimming.CharacterEllipsis;
            date.Margin=new Thickness(4,0,0,0);
            DockTo(caption,date,Dock.Right);caption.Children.Add(title);
            snippet.TextTrimming=TextTrimming.CharacterEllipsis;
            snippet.VerticalAlignment=VerticalAlignment.Top;
            snippet.Margin=new Thickness(8);
            if(!SystemParameters.HighContrast)
            {
                canvas.SetResourceReference(Border.BackgroundProperty,"Subtle");
                canvas.SetResourceReference(Border.CornerRadiusProperty,"CardRadius");
            }
            canvas.Child=previewArea;
            previewArea.SizeChanged+=(_,e)=>{
                double radius=canvas.CornerRadius.TopLeft;
                previewArea.Clip=new RectangleGeometry(new Rect(e.NewSize),radius,radius);
            };
            Children.Add(canvas);Children.Add(caption);
            IsVisibleChanged+=(_,_)=>{if(IsVisible)Start();else reading?.Cancel();};
        }
        internal void Detach()
        {
            reading?.Cancel();reading=null;entry=null;data=null;missing=false;
            image.Source=null;snippet.Text=title.Text=date.Text="";previewArea.Children.Clear();
        }
        internal void Bind(LibraryItem item)
        {
            Detach();entry=item;
            title.Text=item.Title.Replace('\r',' ').Replace('\n',' ');
            date.Text=DateLabel(item.Time);
            if(item.Kind=="text")data=new(item.Text);
            else if(owner.cache.TryGetValue((owner.mode,item.Revision,item.Hash),out var cached))data=cached;
            else if(ContentPreview.Format(item)=="文件")data=new("文件格式预览待实现");
            Layout();Start();
        }
        internal void Layout()
        {
            if(entry==null)return;
            bool list=owner.view.List;
            ColumnDefinitions[0].Width=list?new GridLength(92+owner.view.Zoom*16):new GridLength(1,GridUnitType.Star);
            SetColumnSpan(canvas,list?1:2);
            SetColumnSpan(caption,list?1:2);
            SetColumn(caption,list?1:0);
            SetRow(caption,list?0:1);
            caption.Margin=list?new Thickness(8,0,4,0):new Thickness(4,2,4,0);
            caption.VerticalAlignment=VerticalAlignment.Center;
            title.FontSize=list?14:12;
            if(list)title.ClearValue(ForegroundProperty);else Tone(title,"Secondary");
            previewArea.Children.Clear();
            if(data?.Image!=null)
            {
                image.Source=data.Image;
                image.Stretch=entry.Kind=="file"?Stretch.Uniform:Stretch.UniformToFill;
                previewArea.Children.Add(image);
                if(entry.Kind=="video")
                {
                    var play=Glyph("\uE768");
                    play.HorizontalAlignment=HorizontalAlignment.Center;
                    var badge=new Border{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
                        Padding=new Thickness(8),Child=play,Background=SystemColors.WindowBrush};
                    badge.SetResourceReference(Border.CornerRadiusProperty,"CardRadius");
                    if(!SystemParameters.HighContrast)badge.SetResourceReference(Border.BackgroundProperty,"Surface");
                    previewArea.Children.Add(badge);
                }
            }
            else if(data?.Peaks is {} peaks)previewArea.Children.Add(new Envelope(peaks));
            else
            {
                snippet.Text=missing?"本机无有效副本，选择预览可尝试下载":
                    data==null?"正在读取…":data.Text[..Math.Min(600,data.Text.Length)].Trim();
                if(snippet.Text.Length==0)snippet.Text="没有可显示的正文";
                if(entry.Kind!="text")snippet.Text=ContentPreview.Format(entry)+"\n"+snippet.Text;
                snippet.FontSize=list?12:14;
                if(list)
                {
                    ColumnDefinitions[0].Width=new GridLength(1,GridUnitType.Star);
                    SetColumnSpan(canvas,2);SetColumnSpan(caption,2);SetColumn(caption,0);SetRow(caption,1);
                    snippet.Margin=new Thickness(8,2,8,2);
                    snippet.Text=snippet.Text.Replace('\n',' ').Replace('\r',' ');
                }
                else snippet.Margin=new Thickness(12,8,12,8);
                previewArea.Children.Add(snippet);
            }
        }
        private async void Start()
        {
            if(data!=null||entry==null||!IsVisible||owner.demo||owner.disposed||reading is {IsCancellationRequested:false})return;
            using var source=CancellationTokenSource.CreateLinkedTokenSource(owner.shutdown.Token);
            reading=source;
            var ct=source.Token;
            var item=entry;
            var store=owner.store;
            try
            {
                await owner.decoding.WaitAsync(ct);
                ContentPreview? content;
                try
                {
                    content=await Task.Run(async()=>await store.ValidAsync(item,ct)?
                        await ContentPreview.Read(store.Blob(item),item,ct):null,ct);
                }
                finally{owner.decoding.Release();}
                if(ct.IsCancellationRequested||reading!=source)return;
                if(content!=null)owner.RememberPreview(item,content);
                missing=content==null;
                data=content;
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){return;}
            catch(Exception){if(ct.IsCancellationRequested||reading!=source)return;data=new("预览不可用，请检查文件或系统解码器");}
            finally{if(reading==source)reading=null;}
            Layout();
        }
    }

    private sealed class Envelope(byte[] samples) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            if(samples.Length==0)return;
            var brush=TryFindResource("Info") as Brush??SystemColors.WindowTextBrush;
            int bars=Math.Max(1,(int)(ActualWidth-16)/4);
            for(int i=0;i<bars;i++)
            {
                int begin=i*samples.Length/bars,end=Math.Max(begin+1,(i+1)*samples.Length/bars);
                int peak=0;
                for(int k=begin;k<end;k++)peak=Math.Max(peak,(int)samples[k]);
                double h=Math.Max(1,(ActualHeight-16)*peak/255);
                dc.DrawRectangle(brush,null,new Rect(8+i*4,(ActualHeight-h)/2,2,h));
            }
        }
    }
}
