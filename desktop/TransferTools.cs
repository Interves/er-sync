using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms=System.Windows.Forms;

namespace Berry;

public partial class MainWindow
{
    void TransferSettings()
    {
        var sheet=new Sheet(this,"快传设置");
        var quick=engine.Quick;
        sheet.Note("图片发送质量 · 只处理发送副本，原文件保持不变。");
        for(int i=0;i<3;i++)
        {
            var mode=(PictureMode)i;
            sheet.Command(QuickTools.Modes[i]+new[]{"  ·  不转换","  ·  最长边 2560","  ·  最长边 1280"}[i],()=>{
                try { quick.Configure(mode,quick.SortDevices);Report("图片发送 · "+QuickTools.Modes[(int)mode]); }
                catch(Exception ex){Report(ex.Message);}
            },mode==quick.Quality);
        }
        sheet.Note("高清和轻量优先发送较小的 JPEG。透明图、动图和无法转换的图片沿用原图。");
        sheet.Command("按设备分目录  ·  "+(quick.SortDevices?"已开启":"已关闭"),()=>{
            try {quick.Configure(quick.Quality,!quick.SortDevices);Report(quick.SortDevices?"已按设备分目录":"已使用统一目录");}
            catch(Exception ex){Report(ex.Message);}
        });
        sheet.Note("多设备时，普通文件和永久保留的图片会按来源放入接收目录下的子文件夹，已有文件不移动。");
        sheet.Command("发送文件夹…",ChooseFolder);
        sheet.Command("关闭");
        sheet.ShowDialog();
    }

    void ChooseFolder()
    {
        var id=Devices.Selected;
        if(!ReadyToSend(id)) return;
        using var picker=new Forms.FolderBrowserDialog {Description="选择整个文件夹，打包成 ZIP 发送到 "+PeerName(id),ShowNewFolderButton=false};
        if(picker.ShowDialog(new OwnerHandle(this))==Forms.DialogResult.OK) _=SendQuick([picker.SelectedPath],id);
    }

    static IEnumerable<PackageEntry> FolderItems(string path,string relative,int depth=0)
    {
        if(depth>=64) throw new IOException("文件夹层级过深");
        bool folder=Directory.Exists(path);
        ShellMenu.CheckLocal(path,null,folder);
        if(!folder)
        {
            yield return new PackageEntry(relative,()=>{
                ShellMenu.CheckLocal(path);
                return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            });
            yield break;
        }
        yield return new PackageEntry(relative,null);
        foreach(string child in Directory.EnumerateFileSystemEntries(path))
            foreach(var item in FolderItems(child,relative+"/"+Path.GetFileName(child),depth+1))
                yield return item;
    }

    async Task<string> QueuePaths(string[] paths,string id)
    {
        if(!paths.Any(Directory.Exists)) return await engine.Quick.SendFilesAsync(paths,id);
        string name=paths.Length==1 ? Path.GetFileName(paths[0]) : $"快传_{DateTime.Now:yyyyMMdd_HHmmss}";
        if(!ShellMenu.Valid(paths)) throw new IOException("请选择普通本地文件夹，不能发送整个磁盘。");
        Notice.Text="正在打包 "+name+".zip…";
        return await engine.Quick.SendPackageAsync(name,paths.SelectMany(p=>FolderItems(p,Path.GetFileName(p))),id);
    }

    static bool CompressPhoto(QuickSource source, PictureMode mode,string path)
    {
        using var input=source.Open();
        if(!input.CanSeek || input.Length>64L*1024*1024) return false;
        try
        {
            var frame=BitmapFrame.Create(input,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
            if((long)frame.PixelWidth*frame.PixelHeight>48000000 || frame.Decoder?.Frames.Count>1) return false;
            int orientation=1;
            if(frame.Metadata is BitmapMetadata meta && meta.Format=="jpg" && meta.GetQuery("/app1/ifd/{ushort=274}") is ushort tag)
                orientation=tag;
            double scale=Math.Min(1,(mode==PictureMode.High ? 2560d:1280d)/Math.Max(frame.PixelWidth,frame.PixelHeight));
            var transform=new TransformGroup();
            transform.Children.Add(new ScaleTransform(scale,scale));
            if(orientation is 2 or 4 or 5 or 7) transform.Children.Add(new ScaleTransform(-1,1));
            if(orientation>=3) transform.Children.Add(new RotateTransform(orientation switch {3 or 4=>180,5 or 8=>270, _=>90}));
            var reduced=new TransformedBitmap(frame,transform);
            var pixels=new WriteableBitmap(new FormatConvertedBitmap(reduced,PixelFormats.Bgra32,null,0));
            if(frame.Format!=PixelFormats.Bgr24 && frame.Format!=PixelFormats.Bgr32)
            {
                var row=new byte[pixels.PixelWidth*4];
                for(int y=0;y<pixels.PixelHeight;y++)
                {
                    pixels.CopyPixels(new Int32Rect(0,y,pixels.PixelWidth,1),row,row.Length,0);
                    for(int k=3;k<row.Length;k+=4) if(row[k]!=255) return false;
                }
            }
            var encoder=new JpegBitmapEncoder {QualityLevel=mode==PictureMode.High?90:72};
            encoder.Frames.Add(BitmapFrame.Create(pixels));
            using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            encoder.Save(output);
            return output.Length>0 && output.Length<input.Length;
        }
        catch(Exception ex) when(ex is NotSupportedException or ArgumentException or FileFormatException or InvalidOperationException) {return false;}
    }

    void CornerMenu(ContextMenu menu)
    {
        void Item(string text,Action action,bool enabled=true)
        {
            var item=new MenuItem {Header=text,IsEnabled=enabled};
            item.Click+=(_,_)=>Dispatcher.BeginInvoke(action);
            menu.Items.Add(item);
        }
        var id=Devices.Selected;
        Item("发送剪贴板到 "+Destination,()=>SendClip(id),Destination!="" && !busy);
        var picker=new MenuItem {Header="切换设备"};
        foreach(var d in Targets())
        {
            var item=new MenuItem {Header=d.Caption,IsChecked=d.Current};
            item.Click+=(_,_)=>ChooseDevice(d.Id);
            picker.Items.Add(item);
        }
        picker.IsEnabled=picker.Items.Count>0;
        menu.Items.Add(picker);
        Item("最近图片",()=>ShowRecentPictures());
        Item("发送文件夹…",ChooseFolder,Destination!="");
        Item("快传设置 · "+QuickTools.Modes[(int)engine.Quick.Quality],TransferSettings);
        menu.Items.Add(new Separator());
    }
}
