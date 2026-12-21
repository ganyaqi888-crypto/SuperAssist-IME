using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

// The document owns the selection, including intermediate IME input. Snapshots go
// one way: only opening another note or accepting an explicit edit rebuilds it.
internal sealed class MemoEditor:RichTextBox
{
    internal Func<string,bool,FrameworkElement> Media=null!;
    internal Action<IDataObject>? PasteData;
    internal Func<IDataObject?> ReadClipboard=Clipboard.GetDataObject;
    string? snapshot;
    public MemoEditor()
    {
        IsDocumentEnabled=true;
        AcceptsReturn=true;AllowDrop=false;UndoLimit=100;
        FontSize=15;VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        BorderThickness=new Thickness(0);Background=Brushes.Transparent;
        SetResourceReference(ForegroundProperty,"Ink");
        SetResourceReference(CaretBrushProperty,"Ink");
        Padding=new Thickness(6,5,6,6);
        Document.Resources[typeof(Paragraph)]=new Style(typeof(Paragraph)){
            Setters={new Setter(Block.MarginProperty,new Thickness(0))}};
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste,(_,e)=>{
            e.Handled=true;
            if(!IsReadOnly)try{if(ReadClipboard() is {} data)PasteData?.Invoke(data);}
            catch{PasteData?.Invoke(new DataObject());}
        },(_,e)=>{e.CanExecute=!IsReadOnly;e.Handled=true;}));
        // Avoid the framework's XAML package deserializer, including on Shift+Insert.
        DataObject.AddPastingHandler(this,(_,e)=>{
            e.CancelCommand();
            if(!IsReadOnly)PasteData?.Invoke(e.SourceDataObject);
        });
    }
    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        snapshot=null;
        // WPF undo restores embedded UI as an empty Grid, retaining only
        // properties of its InlineUIContainer. Rehydrate without touching the
        // text container, which would otherwise invalidate the redo stack.
        if(e.UndoAction is UndoAction.Redo or UndoAction.Undo){
            for(TextPointer? at=Document.ContentStart;at!=null;at=at.GetNextContextPosition(LogicalDirection.Forward)){
                if(at.GetPointerContext(LogicalDirection.Forward)!=TextPointerContext.ElementStart||
                    at.GetAdjacentElement(LogicalDirection.Forward) is not InlineUIContainer {Tag:string tag,Child:Grid grid}||
                    grid.Children.Count!=0)continue;
                var m=Memo.MediaTag.Match(tag);
                if(m.Success)grid.Children.Add(Media(m.Groups[2].Value,m.Groups[1].Value=="图片"));
            }
        }
        base.OnTextChanged(e);
    }
    internal string Text
    {
        get=>snapshot??=Serialize();
        set{
            using(DeclareChangeBlock()){
                Document.Blocks.Clear();
                int pos=0;
                var p=new Paragraph();Document.Blocks.Add(p);
                void Append(string chunk){
                    var lines=chunk.ReplaceLineEndings("\n").Split('\n');
                    for(int i=0;i<lines.Length;i++){
                        if(i>0){p=new Paragraph();Document.Blocks.Add(p);}
                        if(lines[i].Length>0)p.Inlines.Add(new Run(lines[i]));
                    }
                }
                foreach(Match m in Memo.MediaTag.Matches(value)){
                    Append(value[pos..m.Index]);
                    p.Inlines.Add(new InlineUIContainer(Media(m.Groups[2].Value,m.Groups[1].Value=="图片")){Tag=m.Value});
                    pos=m.Index+m.Length;
                }
                Append(value[pos..]);
                CaretPosition=Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
            }
            snapshot=null;
        }
    }
    string Serialize(){
        var s=new StringBuilder();
        bool paragraph=false;
        for(TextPointer? at=Document.ContentStart;at!=null;){
            var kind=at.GetPointerContext(LogicalDirection.Forward);
            if(kind==TextPointerContext.Text){
                string run=at.GetTextInRun(LogicalDirection.Forward);
                s.Append(run);at=at.GetPositionAtOffset(run.Length);continue;
            }
            if(kind==TextPointerContext.ElementStart){
                switch(at.GetAdjacentElement(LogicalDirection.Forward)){
                    case Paragraph:
                        if(paragraph)s.Append("\r\n");
                        paragraph=true;break;
                    case LineBreak:s.Append("\r\n");break;
                    case InlineUIContainer {Tag:string tag}:s.Append(tag);break;
                }
            }
            at=at.GetNextContextPosition(LogicalDirection.Forward);
        }
        return s.ToString();
    }
    internal void ReplaceSelection(string content){
        using(DeclareChangeBlock()){
            Selection.Text=content;
            CaretPosition=Selection.End;
        }
    }
    internal void Embed(LibraryItem[] items){
        if(items.Length==0)return;
        using(DeclareChangeBlock()){
            if(!Selection.IsEmpty)Selection.Text="";
            var at=Selection.Start;
            if(at.Paragraph is {} line&&at.CompareTo(line.ContentStart.GetInsertionPosition(LogicalDirection.Forward))>0)at=at.InsertParagraphBreak();
            foreach(var item in items){
                bool image=item.Kind=="image";
                string tag=$"【{(image?"图片":"视频")}·{item.Id}】";
                var node=new InlineUIContainer(Media(item.Id,image),at){Tag=tag};
                // Reuse an existing paragraph break at the end of a line.
                // A mid-sentence insertion needs a new break before its suffix.
                at=node.ElementEnd.GetPointerContext(LogicalDirection.Forward)==TextPointerContext.ElementEnd&&
                    node.Parent is Paragraph {NextBlock:Paragraph next}
                    ?next.ContentStart.GetInsertionPosition(LogicalDirection.Forward)
                    :node.ElementEnd.InsertParagraphBreak();
            }
            CaretPosition=at;
        }
    }

    internal static bool Supported(string path)=>Path.GetExtension(path).ToLowerInvariant()
        is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".mp4";
    internal static (string[] files,BitmapSource? image,string? text) Decode(IDataObject data){
        if(data.GetData(DataFormats.FileDrop) is string[] files && files.Any(Supported))
            return (files.Where(Supported).ToArray(),null,null);
        BitmapSource? img=null;
        if(data.GetData("PNG",false) is Stream stream && stream.CanSeek && stream.Length is >0 and <=33554432){
            try{
                stream.Position=0;
                var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None).Frames[0];
                Validate(frame);
                img=new WriteableBitmap(frame);
            }catch(NotSupportedException){}catch(FileFormatException){}
        }
        if(img==null&&data.GetData(DataFormats.Bitmap) is BitmapSource bitmap){
            Validate(bitmap);img=new WriteableBitmap(bitmap);
        }
        if(img!=null){img.Freeze();return ([],img,null);}
        return ([],null,data.GetData(DataFormats.UnicodeText) as string);
    }
    static void Validate(BitmapSource b){
        if((long)b.PixelHeight*b.PixelWidth>32000000||b.PixelHeight>20000||b.PixelWidth>20000)
            throw new InvalidDataException();
    }
}
