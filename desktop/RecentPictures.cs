using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Runtime.InteropServices;

namespace Berry;

public partial class MainWindow
{
    Window? photos;
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int PhotoStyle(IntPtr handle,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW")] static extern int SetPhotoStyle(IntPtr handle,int index,int value);

    async void KeepPicture(string path)
    {
        var quick=engine.Quick;
        var item=quick.History.Items.FirstOrDefault(r=>r.Incoming && r.LocalPath==path && r.State==QuickState.Completed);
        if(item==null || quick.Cache?.Owns(path)!=true) {Report("图片已保留或缓存已清理");return;}
        string? id=quick.SourceDevice(item);
        var saved=id==null ? "" : ReceiveFor(id).Folder;
        var folder=Directory.Exists(saved) ? saved : LastQuickFolder();
        try
        {
            var result=await Task.Run(()=>quick.Retain(path,folder,item.Name,id));
            if(!closing)
            {
                Notice.Text="已保留至 "+result;
                (receiptTip??=new ReceiptTip(Brand.Source)).Show("已永久保留 · 右键定位",corner,null,()=>LocateQuick(result));
            }
        }
        catch(Exception ex) { if(!closing) Report("保留失败："+ex.Message); }
    }

    static BitmapSource Thumbnail(string path)
    {
        using var input=File.OpenRead(path);
        if(input.Length>PictureLimit) throw new IOException();
        var frame=BitmapFrame.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        ValidatePixels(frame);
        using var source=File.OpenRead(path);
        var image=new BitmapImage();
        image.BeginInit(); image.CacheOption=BitmapCacheOption.OnLoad;
        if(frame.PixelWidth>frame.PixelHeight) image.DecodePixelWidth=160; else image.DecodePixelHeight=160;
        image.StreamSource=source; image.EndInit();
        image.Freeze();
        return image;
    }

    void ShowRecentPictures(string[]? batch=null)
    {
        if(closing) return;
        var paths=batch ?? engine.Quick.History.Items.Where(x=>x.Incoming && x.State==QuickState.Completed &&
            ImageCache.Image(x.Name) && x.LocalPath!="").Select(x=>x.LocalPath).Distinct().Where(File.Exists).Take(36).ToArray();
        if(paths.Length==0) {Report("暂无可用的接收图片");return;}
        photos?.Close();
        var area=SystemParameters.WorkArea;
        var panel=new StackPanel {Margin=new Thickness(12)};
        var window=photos=new Window {Title="蓝莓同步 · 最近图片",Style=(Style)FindResource("Shell"),
            WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowActivated=false,ShowInTaskbar=false,
            Topmost=true,Width=356,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.Manual,
            AllowsTransparency=true,Background=Brushes.Transparent,Content=new Border{Child=panel,CornerRadius=new CornerRadius(14),
                Background=Brushes.White, BorderBrush=(Brush)FindResource("Line"),BorderThickness=new Thickness(1)}};
        window.SourceInitialized+=(_,_)=>{
            var handle=new WindowInteropHelper(window).Handle;
            SetPhotoStyle(handle,-20,PhotoStyle(handle,-20)|0x08000080);
        };
        var header=new DockPanel();
        var close=new Button{Content="×",Style=(Style)FindResource("Plain"),Padding=new Thickness(8,0,8,0)};
        close.Click+=(_,_)=>window.Close();
        DockPanel.SetDock(close,Dock.Right);
        header.Children.Add(close);
        var title=new TextBlock{Text=$"收到 {paths.Length} 张 · 点图复制",VerticalAlignment=VerticalAlignment.Center,
            FontWeight=FontWeights.SemiBold};
        header.Children.Add(title);
        panel.Children.Add(header);
        var grid=new WrapPanel();
        panel.Children.Add(new ScrollViewer{Content=grid,MaxHeight=Math.Min(area.Height*.55,272),VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        panel.Children.Add(new TextBlock {Text="右键可定位或永久保留",Style=(Style)FindResource("Small"),Margin=new Thickness(4,6,0,0)});
        var timeout=new DispatcherTimer{Interval=TimeSpan.FromSeconds(8)};
        timeout.Tick+=(_,_)=>{ if(!window.IsMouseOver && !grid.Children.OfType<Button>().Any(b=>b.ContextMenu?.IsOpen==true)) window.Close(); };
        window.Closed+=(_,_)=>{timeout.Stop();if(photos==window)photos=null;};
        window.SizeChanged+=(_,_)=>{window.Left=area.Right-window.ActualWidth-12;window.Top=area.Bottom-window.ActualHeight-12;};
        var pending=new List<(Image Image,string Path)>();
        foreach(string path in paths)
        {
            var image=new Image{Stretch=Stretch.Uniform};
            pending.Add((image,path));
            var button=new Button{Content=image,Width=98,Height=80,Padding=new Thickness(3),Margin=new Thickness(3),
                Background=(Brush)FindResource("Pale"),ToolTip=Path.GetFileName(path),ContextMenu=FileLocationMenu(path)};
            button.Click+=async (_,_)=>{
                int request=++photoRequest;
                try
                {
                    var bitmap=await Task.Run(()=>ReadPicture(path));
                    if(window!=photos || request!=photoRequest) return;
                    Clipboard.SetImage(bitmap);ManualCopy();copiedClip=null;
                    title.Text="已复制 · 可继续选图";
                    foreach(Button other in grid.Children) other.BorderBrush=(Brush)FindResource("Line");
                    button.BorderBrush=(Brush)FindResource("Blue");
                }
                catch(Exception) {title.Text="无法复制，请右键定位原图";}
            };
            grid.Children.Add(button);
        }
        window.Show();
        if(batch!=null) timeout.Start();
        _=Load();
        async Task Load()
        {
            foreach(var item in pending)
            {
                if(window!=photos) break;
                try {item.Image.Source=await Task.Run(()=>Thumbnail(item.Path));}
                catch(Exception) {if(item.Image.Parent is Button button) button.Content="查看原图";}
            }
        }
    }
    int photoRequest;
}
