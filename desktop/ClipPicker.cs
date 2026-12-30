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
    Action? submitClips, refreshClipPanel;
    Action<bool>? switchClips;
    CancellationTokenSource? clipLoad;

    void OnClipTab(object sender,RoutedEventArgs e) => switchClips?.Invoke(sender==ClipInboxTab);
    void OnSubmitClips(object sender,RoutedEventArgs e) => submitClips?.Invoke();
    void OnDismissClips(object sender,RoutedEventArgs e) => DismissClips();

    void OutsideClipPreview(object sender,System.Windows.Input.MouseButtonEventArgs e)
    {
        if(!ClipCard.IsMouseOver && !SendClipButton.IsMouseOver) DismissClips();
    }

    void DismissClips()
    {
        if(clipLoad==null) return;
        PreviewMouseDown-=OutsideClipPreview;
        submitClips=null;
        refreshClipPanel=null;
        switchClips=null;
        ClipInbox.Content=null;
        clipLoad.Cancel();
        clipLoad.Dispose();
        clipLoad=null;
        ClipOverlay.Visibility=Visibility.Collapsed;
        ClipList.Content=null;
        SendClipButton.ClearValue(BackgroundProperty);
        SendClipButton.ClearValue(ForegroundProperty);
        RefreshClipboard();
    }

    void PickClips(string id) => PickClips(id,false);

    void PickClips(string id,bool inbox)
    {
        string peer=PeerName(id), pair=PairId(id);
        if(pair=="" || peer=="") { PickDevice(); return; }
        if(busy || closing || preparingQuick) { Report("请先完成当前操作"); return; }
        if(clipLoad!=null) return;
        var list=new StackPanel();
        var selected=new List<ClipPiece>();
        var shown=new List<ClipPiece>();
        clipLoad=new CancellationTokenSource();
        var cancel=clipLoad.Token;
        int bytes=0;
        bool loaded=false;
        Action? refreshInbox=null;
        submitClips=()=>{if(inbox) ShowTab(false);else Submit();};
        switchClips=ShowTab;
        refreshClipPanel=()=>{
            ClipInboxTab.Content=clipBadge && !inbox?"收到 •":"收到";
            if(inbox) refreshInbox?.Invoke();
        };
        PreviewMouseDown+=OutsideClipPreview;
        ClipCard.Margin=new Thickness(Math.Max(26,SendClipButton.TranslatePoint(new Point(),(UIElement)Content).X),8,0,14);
        ClipList.Content=list;
        ClipList.ScrollToTop();
        ClipHint.Text="正在读取剪贴板…";
        ClipOverlay.Visibility=Visibility.Visible;
        void ShowTab(bool received)
        {
            inbox=received;
            ClipOutTab.Background=(Brush)FindResource(inbox?"Pale":"Blue");
            ClipOutTab.Foreground=inbox?(Brush)FindResource("Blue"):Brushes.White;
            ClipInboxTab.Background=(Brush)FindResource(inbox?"Blue":"Pale");
            ClipInboxTab.Foreground=inbox?Brushes.White:(Brush)FindResource("Blue");
            ClipList.Visibility=ClipFooter.Visibility=inbox?Visibility.Collapsed:Visibility.Visible;
            ClipInbox.Visibility=inbox?Visibility.Visible:Visibility.Collapsed;
            ClipDestination.Text=inbox?"剪贴板":"发送到 "+peer;
            ClipDescription.Text=inbox?"文字保留 5 分钟，图片可点开预览。":"多段文字按勾选顺序换行合并，图片一起快传。";
            SendClipButton.Content=inbox?"发送剪贴板":"发送所选项";
            SendClipButton.Background=(Brush)FindResource(inbox?"Pale":"Blue");
            SendClipButton.Foreground=inbox?(Brush)FindResource("Blue"):Brushes.White;
            UpdateButtons();
            if(inbox) refreshInbox??=BuildClipInbox(id,cancel);
            else if(!loaded) {loaded=true;_=Load();}
            refreshClipPanel?.Invoke();
        }
        void UpdateButtons()
        {
            ClipSubmit.Content=ClipSelection.Caption(selected);
            SendClipButton.ToolTip=inbox?"切换到发送页":ClipSubmit.Content+" · 发往 "+peer;
            ClipSubmit.IsEnabled=selected.Count!=0;
            SendClipButton.IsEnabled=inbox || ClipSubmit.IsEnabled;
        }
        void Select(ClipPiece piece,bool value)
        {
            if(value) selected.Add(piece); else selected.Remove(piece);
            UpdateButtons();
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
        async Task Load()
        {
            bool skipped=false;
            try
            {
                bool text=Clipboard.ContainsText();
                if(text) Add(new ClipPiece(Clipboard.GetText()),null,true);
                if(!text && System.Windows.Clipboard.ContainsFileDropList())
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
            ClipHint.Text="正在加载最近记录…";
            try
            {
                bool enabled=await ReadSystemHistory(Add,Picture,cancel,()=>shown.Count>=ClipSelection.Limit || bytes>=ClipPiece.MaxBytes);
                if(cancel.IsCancellationRequested) return;
                if(!enabled) ClipHint.Text="按 Win + V 开启系统剪贴板历史，即可选择最近复制的内容。";
                else if(shown.Count==0) ClipHint.Text="暂无可用的文字或图片，请先复制。";
                else ClipHint.Text=skipped?"部分内容无法预览。请核对已选项。":"只发送勾选的内容。请勿发送密码或验证码。";
            }
            catch(Exception) { if(!cancel.IsCancellationRequested) ClipHint.Text="系统历史不可用，可发送当前剪贴板内容。"; }
        }
        async void Submit()
        {
            if(cancel.IsCancellationRequested || selected.Count==0 || preparingQuick || busy || closing) return;
            var items=selected.ToArray();
            DismissClips();
            preparingQuick=true;
            try
            {
                // Convert only the selected clipboard bitmaps, never an entire history.
                if(items.Any(IsBmp)) items=await Task.Run(()=>items.Select(item=>IsBmp(item)
                    ? new ClipPiece(HistoryPng(item.Image!),".png") : item).ToArray());
                await ClipSelection.Send(engine,id,items,()=>!closing && PairId(id)==pair && PeerName(id)==peer);
                if(!closing) {RefreshClipboard();Report("已提交到 "+peer);}
            }
            catch(Exception ex) {if(!closing) Report(ex.Message);}
            finally {preparingQuick=false;}
        }
        ShowTab(inbox);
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

    static bool IsBmp(ClipPiece item) => item.Picture && item.Extension.Equals(".bmp",StringComparison.OrdinalIgnoreCase);

    static byte[] HistoryPng(byte[] data)
    {
        using var source=new MemoryStream(data,false);
        var frame=BitmapFrame.Create(source,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
        ValidatePixels(frame);
        using var png=EncodePicture(frame).Open();
        return ReadClipBytes(png,ClipPiece.MaxBytes);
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
