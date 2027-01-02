using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

    static string[] RecentPicturePaths(QuickRecord[] records) => records
        .Where(r=>r.Incoming && r.State==QuickState.Completed && r.LocalPath!="" && ImageCache.Image(r.Name))
        .Select(r=>r.LocalPath).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToArray();

    static string[] DeliveredPictures(QuickJob job) => job.Files
        .Where(f=>f.Delivered && f.LocalPath!="" && ImageCache.Image(f.Name)).Select(f=>f.LocalPath).ToArray();

    int photoOpen, photoRequest;

    async void ShowRecentPictures(string[]? batch=null)
    {
        if(closing) return;
        int request=++photoOpen;
        var paths=batch ?? await Task.Run(()=>RecentPicturePaths(engine.Quick.History.Items));
        if(closing || request!=photoOpen) return;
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
        var grid=PictureGallery(panel,paths,()=>window==photos,window);
        panel.Children.Add(new TextBlock {Text="右键可定位或永久保留",Style=(Style)FindResource("Small"),Margin=new Thickness(4,6,0,0)});
        var timeout=new DispatcherTimer{Interval=TimeSpan.FromSeconds(8)};
        timeout.Tick+=(_,_)=>{ if(!window.IsMouseOver && !grid.Children.OfType<Button>().Any(b=>b.ContextMenu?.IsOpen==true)) window.Close(); };
        window.Closed+=(_,_)=>{timeout.Stop();if(photos==window)photos=null;};
        window.SizeChanged+=(_,_)=>{window.Left=area.Right-window.ActualWidth-12;window.Top=area.Bottom-window.ActualHeight-12;};
        window.Show();
        if(batch!=null) timeout.Start();
    }

    // The inbox and the floating picker differ only in their click action and available space.
    UniformGrid PictureGallery(StackPanel panel,string[] paths,Func<bool> current,Window? popup=null)
    {
        bool inbox=popup==null;
        int columns=inbox ? 4 : 3;
        int rows=inbox ? 3 : Math.Max(1,Math.Min(4,(int)(SystemParameters.WorkArea.Height*.55/86)));
        int capacity=columns*rows, pages=(paths.Length+capacity-1)/capacity;
        int page=-1, revision=0;
        var header=new DockPanel();
        panel.Children.Add(header);
        Button ActionButton(string text,string hint)
        {
            var button=new Button {Content=text,ToolTip=hint,Style=(Style)FindResource("Plain"),Padding=new Thickness(8,0,8,0)};
            DockPanel.SetDock(button,Dock.Right);
            header.Children.Add(button);
            return button;
        }
        if(popup!=null) ActionButton("×","关闭").Click+=(_,_)=>popup.Close();
        else ActionButton("悬浮查看","在右下角点图复制").Click+=(_,_)=>ShowRecentPictures();
        string caption=inbox ? $"最近图片 · {paths.Length} 张" : $"收到 {paths.Length} 张 · 点图复制";
        var title=new TextBlock{Text=caption,VerticalAlignment=VerticalAlignment.Center,
            FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
        var grid=new UniformGrid {Columns=columns,Rows=Math.Min(rows,(paths.Length+columns-1)/columns)};
        panel.Children.Add(grid);
        if(inbox)
        {
            // Keep all three rows and their copy buttons in view on short windows.
            void FitRows() => grid.Height=grid.Rows*(ClipOverlay.ActualHeight<500 ? 80 : 102);
            void Resize(object sender,SizeChangedEventArgs e) => FitRows();
            grid.Loaded+=(_,_)=>{ FitRows(); ClipOverlay.SizeChanged+=Resize; };
            grid.Unloaded+=(_,_)=>ClipOverlay.SizeChanged-=Resize;
            FitRows();
        }
        if(pages>1)
        {
            var next=ActionButton("›","下一页");
            var position=new TextBlock {Style=(Style)FindResource("Small"),VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(position,Dock.Right);
            header.Children.Add(position);
            var previous=ActionButton("‹","上一页");
            previous.FontSize=next.FontSize=20;
            previous.MinWidth=next.MinWidth=32;
            void Go(int index)
            {
                if(index==page || index<0 || index>=pages) return;
                page=index;
                previous.IsEnabled=page>0;
                next.IsEnabled=page<pages-1;
                position.Text=$"{page+1} / {pages}";
                DrawPage(index);
            }
            previous.Click+=(_,_)=>Go(page-1);
            next.Click+=(_,_)=>Go(page+1);
            if(popup!=null) grid.MouseWheel+=(_,e)=>{Go(page+(e.Delta<0?1:-1));e.Handled=true;};
            Go(0);
        }
        else DrawPage(0);
        header.Children.Add(title);
        return grid;

        void DrawPage(int index)
        {
            int render=++revision;
            bool Active()=>render==revision && current() && grid.Parent==panel;
            title.Text=caption;
            _=DrawPicturePage(grid,paths.Skip(index*capacity).Take(capacity),title,inbox,Active);
        }
    }

    async Task DrawPicturePage(UniformGrid grid,IEnumerable<string> paths,TextBlock title,bool inbox,Func<bool> active)
    {
        grid.Children.Clear();
        var pending=new List<(Button Button,Image Image,Button? Copy,string Path)>();
        foreach(string path in paths)
        {
            var image=new Image{Stretch=Stretch.Uniform};
            var preview=new Button{Content=image,Height=inbox?double.NaN:80,Padding=new Thickness(3),Margin=new Thickness(3),
                HorizontalContentAlignment=HorizontalAlignment.Stretch,ToolTip=Path.GetFileName(path),
                Background=(Brush)FindResource("Pale"),ContextMenu=FileLocationMenu(path)};
            Button? copy=null;
            if(inbox)
            {
                var cell=new DockPanel();
                copy=new Button {Content="复制",Style=(Style)FindResource("Plain"),MinHeight=26,Padding=new Thickness(4,2,4,2)};
                copy.Click+=(_,_)=>Copy();
                DockPanel.SetDock(copy,Dock.Bottom);
                cell.Children.Add(copy);
                cell.Children.Add(preview);
                grid.Children.Add(cell);
            }
            else grid.Children.Add(preview);
            preview.Click+=(_,_)=>{
                if(preview.Content!=image) LocateQuick(path);
                else if(inbox) PreviewSavedPicture(this,path);
                else Copy();
            };
            pending.Add((preview,image,copy,path));

            async void Copy()
            {
                int request=++photoRequest;
                try
                {
                    var bitmap=await Task.Run(()=>ReadPicture(path));
                    if(!active() || request!=photoRequest || !grid.IsVisible) return;
                    Clipboard.SetImage(bitmap); ManualCopy();copiedClip=null;
                    if(copy!=null) copy.Content="已复制";
                    else
                    {
                        title.Text="已复制 · 可继续选图";
                        foreach(Button other in grid.Children) other.BorderBrush=(Brush)FindResource("Line");
                        preview.BorderBrush=(Brush)FindResource("Blue");
                    }
                }
                catch(Exception)
                {
                    if(!active() || request!=photoRequest) return;
                    if(copy!=null) copy.Content="复制失败";
                    else title.Text="无法复制，请右键定位原图";
                }
            }
        }

        foreach(var item in pending)
        {
            if(!active()) return;
            try {item.Image.Source=await Task.Run(()=>Thumbnail(item.Path));}
            catch(Exception)
            {
                item.Button.Content="定位原图";
                if(item.Copy!=null) item.Copy.Visibility=Visibility.Hidden;
            }
        }
    }
}
