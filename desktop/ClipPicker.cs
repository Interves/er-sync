using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using WinClip = Windows.ApplicationModel.DataTransfer.Clipboard;
using Formats = Windows.ApplicationModel.DataTransfer.StandardDataFormats;

namespace Berry;

public partial class MainWindow
{
    void PickClips(string id)
    {
        string peer=PeerName(id), pair=PairId(id);
        if(pair=="" || peer=="") { PickDevice(); return; }
        if(busy || closing || preparingQuick) { Report("请先完成当前操作"); return; }
        var sheet=new Sheet(this,"发送剪贴板") {Width=510};
        sheet.Note($"发往 {peer}  ·  多段文字按勾选顺序换行合并，图片一起快传。");
        var choices=sheet.Add(new StackPanel {Margin=new Thickness(0,4,0,4)});
        var list=new StackPanel();
        choices.Children.Add(new ScrollViewer {Content=list, MaxHeight=Math.Min(356,SystemParameters.WorkArea.Height*.42),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var hint=sheet.Note("正在读取剪贴板…");
        var selected=new List<ClipPiece>();
        var shown=new List<ClipPiece>();
        var send=sheet.Command(ClipSelection.Caption(selected),primary:true,stay:true);
        send.IsEnabled=false;
        using var stop=new CancellationTokenSource();
        var cancel=stop.Token;
        int bytes=0;
        void Select(ClipPiece piece,bool value)
        {
            if(value) selected.Add(piece); else selected.Remove(piece);
            send.Content=ClipSelection.Caption(selected);
            send.IsEnabled=selected.Count!=0;
        }
        bool Add(ClipPiece piece,BitmapSource? thumbnail,bool current)
        {
            if(cancel.IsCancellationRequested || shown.Count>=ClipSelection.Limit ||
               shown.Any(i=>i.Same(piece)) || bytes+(piece.Image?.Length??0)>ClipPiece.MaxBytes) return false;
            bytes+=piece.Image?.Length??0;
            shown.Add(piece);
            var row=new DockPanel();
            var box=new CheckBox {VerticalAlignment=VerticalAlignment.Center, IsHitTestVisible=false,Focusable=false,Margin=new Thickness(0,0,12,0)};
            row.Children.Add(box);
            if(thumbnail!=null)
                row.Children.Add(new Image {Source=thumbnail,Width=88,Height=60,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,12,0)});
            var body=new StackPanel {VerticalAlignment=VerticalAlignment.Center};
            body.Children.Add(new TextBlock {Text=piece.Picture ? "图片  ·  "+FileView.Size(piece.Image!.Length) : piece.Preview,
                TextWrapping=TextWrapping.Wrap,MaxHeight=62,LineHeight=20,TextTrimming=TextTrimming.CharacterEllipsis});
            body.Children.Add(new TextBlock {Text=(current?"当前剪贴板":"剪贴板历史")+(piece.Picture?"":$"  ·  {piece.Text.Length} 个字符"),
                Style=(Style)FindResource("Small"),Margin=new Thickness(0,4,0,0)});
            row.Children.Add(body);
            var card=new Button {Content=row,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(12,9,12,9),
                Margin=new Thickness(0,0,4,6)};
            void Toggle()
            {
                bool value=box.IsChecked!=true;
                box.IsChecked=value;
                card.Background=value?(Brush)FindResource("Pale"):Brushes.White;
                card.BorderBrush=(Brush)FindResource(value?"Blue":"Line");
                Select(piece,value);
            }
            card.Click+=(_,_)=>Toggle();
            if(current && shown.Count==1) Toggle();
            list.Children.Add(card);
            return true;
        }
        async Task Picture(byte[] data,string extension,bool current)
        {
            if(data.Length+bytes>ClipPiece.MaxBytes) return;
            var image=await Task.Run(()=>ClipThumbnail(data),cancel);
            Add(new ClipPiece(data,extension),image,current);
        }
        async void Load(object? sender,EventArgs args)
        {
            sheet.ContentRendered-=Load;
            bool skipped=false;
            try
            {
                if(Clipboard.ContainsText()) Add(new ClipPiece(Clipboard.GetText()),null,true);
                else if(System.Windows.Clipboard.ContainsFileDropList())
                {
                    foreach(string path in System.Windows.Clipboard.GetFileDropList())
                    {
                        if(cancel.IsCancellationRequested || shown.Count>=ClipSelection.Limit) break;
                        if(!PicturePath(path) || !ShellMenu.Valid([path])) continue;
                        try
                        {
                            var data=await Task.Run(()=>{
                                ShellMenu.CheckLocal(path,engine.Quick.History);
                                using var source=File.OpenRead(path);
                                return ReadClipBytes(source,ClipPiece.MaxBytes-bytes);
                            },cancel);
                            await Picture(data,Path.GetExtension(path),true);
                        }
                        catch(Exception){ skipped=true; }
                    }
                }
                else if(Clipboard.ContainsImage())
                {
                    var bitmap=ReadClipboardPicture();
                    var data=await Task.Run(()=>{
                        using var input=EncodePicture(bitmap).Open();
                        return ReadClipBytes(input,ClipPiece.MaxBytes);
                    },cancel);
                    await Picture(data,".png",true);
                }
            }
            catch(Exception) { skipped=true; }
            if(cancel.IsCancellationRequested) return;
            hint.Text="正在加载最近记录…";
            try
            {
                bool enabled=await ReadSystemHistory(Add,Picture,cancel,()=>shown.Count>=ClipSelection.Limit || bytes>=ClipPiece.MaxBytes);
                if(!enabled) hint.Text="按 Win + V 开启系统剪贴板历史，即可选择最近复制的内容。";
                else if(shown.Count==0) hint.Text="暂无可用的文字或图片，请先复制。";
                else hint.Text=skipped?"部分内容无法预览。请核对已选项。":"只发送勾选的内容。请勿发送密码或验证码。";
            }
            catch(Exception) { if(!cancel.IsCancellationRequested) hint.Text="系统历史不可用，可发送当前剪贴板内容。"; }
        }
        sheet.ContentRendered+=Load;
        sheet.Closed+=(_,_)=>stop.Cancel();
        send.Click+=async (_,_)=>{
            if(selected.Count==0 || preparingQuick || busy) return;
            var items=selected.ToArray();
            sheet.Close();
            preparingQuick=true;
            try
            {
                await ClipSelection.Send(engine,id,items,()=>!closing && PairId(id)==pair && PeerName(id)==peer);
                if(!closing) {RefreshClipboard();Report("已提交到 "+peer);}
            }
            catch(Exception ex) {if(!closing) Report(ex.Message);}
            finally {preparingQuick=false;}
        };
        sheet.ShowDialog();
    }

    static byte[] ReadClipBytes(Stream stream,int remaining)
    {
        if(stream.Length<=0 || stream.Length>remaining) throw new IOException("图片过大");
        var bytes=new byte[(int)stream.Length];
        for(int offset=0;offset<bytes.Length;)
        {
            int count=stream.Read(bytes,offset,bytes.Length-offset);
            if(count==0) throw new EndOfStreamException();
            offset+=count;
        }
        return bytes;
    }

    static BitmapImage ClipThumbnail(byte[] data)
    {
        using var input=new MemoryStream(data,false);
        var frame=BitmapFrame.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        ValidatePixels(frame);
        using var preview=new MemoryStream(data,false);
        var image=new BitmapImage();
        image.BeginInit();
        image.CacheOption=BitmapCacheOption.OnLoad;
        if(frame.PixelWidth>frame.PixelHeight) image.DecodePixelWidth=180; else image.DecodePixelHeight=180;
        image.StreamSource=preview;
        image.EndInit();
        image.Freeze();
        return image;
    }

    // WinRT support varies by Windows version. The current WPF item remains usable without history.
    static async Task<bool> ReadSystemHistory(Func<ClipPiece,BitmapSource?,bool,bool> add,
        Func<byte[],string,bool,Task> picture,CancellationToken cancel,Func<bool> full)
    {
        if(!WinClip.IsHistoryEnabled()) return false;
        var history=await WinClip.GetHistoryItemsAsync().AsTask(cancel);
        if(history.Status!=Windows.ApplicationModel.DataTransfer.ClipboardHistoryItemsResultStatus.Success) return false;
        foreach(var entry in history.Items)
        {
            if(cancel.IsCancellationRequested || full()) break;
            try
            {
                var view=entry.Content;
                if(view.Contains(Formats.Text)) add(new ClipPiece(await view.GetTextAsync().AsTask(cancel)),null,false);
                else if(view.Contains(Formats.Bitmap))
                {
                    var reference=await view.GetBitmapAsync().AsTask(cancel);
                    using var random=await reference.OpenReadAsync().AsTask(cancel);
                    using var stream=random.AsStreamForRead();
                    var data=await Task.Run(()=>ReadClipBytes(stream,ClipPiece.MaxBytes),cancel);
                    string ext=data[0] switch {0x89=>".png",0xff=>".jpg",0x42=>".bmp",0x47=>".gif",_=>""};
                    if(ext!="") await picture(data,ext,false);
                }
            }
            catch(Exception) { /* A history entry can expire while the list is open. */ }
        }
        return true;
    }
}
