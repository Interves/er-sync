using Android.Content;
using Android.Graphics;
using Android.Widget;
using Android.Views;
using Uri=Android.Net.Uri;
using Path=System.IO.Path;

namespace Berry;

internal sealed partial class MobileSession
{
    internal Task SendFolder(string folder,string name,string id,CancellationToken cancel) =>
        Engine.Quick.SendPackageAsync(name,store.FolderItems(folder,name),id,cancel);
}

public sealed partial class MainActivity
{
    void TransferSettings()
    {
        var quick=engine.Quick;
        var panel=Description("只处理发送副本。高清、轻量优先发送更小的 JPEG，透明图、动图和无法转换的图片沿用原图。");
        var dialog=Sheet("快传设置",panel);
        void Apply(PictureMode mode,bool sort)
        {
            try { quick.Configure(mode,sort);BriefSuccess("已保存快传设置"); }
            catch(Exception ex) {Notice(ex.Message);}
        }
        for(int i=0;i<3;i++)
        {
            var mode=(PictureMode)i;
            Option(panel,dialog,QuickTools.Modes[i]+new[]{"  ·  不转换","  ·  最长边 2560","  ·  最长边 1280"}[i],
                ()=>Apply(mode,quick.SortDevices),mode==quick.Quality);
        }
        Option(panel,dialog,"按设备分目录 · "+(quick.SortDevices?"已开启":"已关闭"),()=>Apply(quick.Quality,!quick.SortDevices));
        Put(panel,Text("多设备时，普通文件和永久保留的图片按来源分目录，已有文件不移动。",13,Sub),top:8);
    }

    void ChooseFolder()
    {
        if(SendTarget is not { } id) {PickDevice();return;}
        var target=session.Link(id);
        browser.Pick("选择打包发送的文件夹",true,false,paths=>{
            string folder=paths.Single();
            string name=Path.GetFileName(Location(folder).TrimEnd('/'));
            Confirm("发送文件夹","将「"+name+"」及所有子目录打包为 ZIP 发往 "+PeerName(id)+"。","打包发送",()=>{
                if(loop==null || target==null || session.Link(id)!=target){ Notice("设备已变化");return; }
                var cancel=loop.Token;
                _=Run("正在打包 "+name+".zip…",async ()=>{
                    await session.SendFolder(folder,name,id,cancel);
                    if(loop!=null && !stopped) UpdateQuick();
                },false);
            });
        });
    }

    internal static bool CompressPhoto(QuickSource file,PictureMode quality,string path)
    {
        try
        {
            int max=quality==PictureMode.High?2560:1280;
            long length=file.CachedStamp?.Size ?? -1;
            using var opts=new BitmapFactory.Options{InJustDecodeBounds=true,InScaled=false};
            using(var stream=file.Open())
            {
                if(length<0 && stream.CanSeek) length=stream.Length;
                BitmapFactory.DecodeStream(stream,null,opts)?.Dispose();
            }
            int edge=Math.Max(opts.OutWidth,opts.OutHeight);
            if(edge<=0 || edge>32768 || opts.OutMimeType is not ("image/jpeg" or "image/png" or "image/bmp")) return false;
            int sample=1;
            while(edge/(sample*2)>=max) sample*=2;
            opts.InJustDecodeBounds=false;opts.InSampleSize=sample;
            int orientation=1;
            if(opts.OutMimeType=="image/jpeg")
            {
                using var metadata=file.Open();
                using var exif=new Android.Media.ExifInterface(metadata);
                orientation=exif.GetAttributeInt("Orientation",1);
            }
            using var input=file.Open();
            using var original=BitmapFactory.DecodeStream(input,null,opts);
            if(original==null) return false;
            if(original.HasAlpha)
            {
                var pixels=new int[original.Width];
                for(int y=0;y<original.Height;y++)
                {
                    original.GetPixels(pixels,0,original.Width,0,y,original.Width,1);
                    if(pixels.Any(p=>(p>>>24)!=255)) return false;
                }
            }
            using var matrix=new Matrix();
            float scale=Math.Min(1f,(float)max/Math.Max(original.Width,original.Height));
            matrix.SetScale(orientation is 2 or 4 or 5 or 7 ? -scale : scale,scale);
            matrix.PostRotate(orientation switch {3 or 4=>180,5 or 8=>270,6 or 7=>90,_=>0});
            var bitmap=Bitmap.CreateBitmap(original,0,0,original.Width,original.Height,matrix,true);
            try
            {
                using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                return bitmap.Compress(Bitmap.CompressFormat.Jpeg!,quality==PictureMode.High?90:72,output) &&
                    output.Length>0 && (length<0 || output.Length<length);
            }
            finally { if(bitmap!=original) bitmap.Dispose(); }
        }
        catch(Exception ex) when(ex is Java.Lang.RuntimeException or Java.IO.IOException or NotSupportedException) {return false;}
    }

    void KeepPicture(QuickRecord item)
    {
        var id=engine.Quick.SourceDevice(item);
        string folder=id==null ? "" : session.For(id).Folder;
        if(folder=="" || !HasFolderGrant(folder)) folder=session.QuickFolder;
        void Save(string destination)
        {
            _=Run("正在永久保留图片…",async ()=>{
                string saved=await Task.Run(()=>engine.Quick.Retain(item.LocalPath,destination,item.Name,id));
                if(!stopped) Notice("已保留至 "+Location(saved));
            },false);
        }
        if(folder!="" && HasFolderGrant(folder)) Save(folder);
        else browser.Pick("选择永久保存目录",true,false,paths=>{
            var selected=paths.Single();
            preferences.Edit()!.PutString(MobileSession.Destination,selected)!.Apply();
            Save(selected);
        });
    }

    void RecentPictures(string[]? batch=null,bool automatic=false)
    {
        var paths=batch ?? engine.Quick.History.Items.Where(i=>i.Incoming && i.State==QuickState.Completed &&
            ImageCache.Image(i.Name) && i.LocalPath!="").Select(i=>i.LocalPath).Distinct().Where(HasFolderGrant).Take(36).ToArray();
        if(paths.Length==0) {Notice("暂无可用的接收图片");return;}
        var panel=Box();
        var message=Text("点图复制，长按预览或保留",13,Sub);
        Put(panel,message);
        var sheet=Sheet("最近图片",panel);
        if(automatic) autoPictures=sheet;
        var loaded=new List<Bitmap>();
        var cells=new List<(ImageView Cell,string Path)>();
        sheet.DismissEvent+=(_,_)=>{
            if(autoPictures==sheet) autoPictures=null;
            foreach(var row in cells) row.Cell.SetImageDrawable(null);
            foreach(var b in loaded) b.Dispose();
        };
        var resolver=ContentResolver!;
        LinearLayout rowBox=Box(true);
        for(int n=0;n<paths.Length;n++)
        {
            if(n%3==0) {rowBox=Box(true);Put(panel,rowBox,top:8);}
            string path=paths[n];
            var cell=new ImageView(this){Background=Round(Ice,10),ContentDescription=Path.GetFileName(Location(path))};
            cell.SetScaleType(ImageView.ScaleType.CenterInside);
            cell.SetPadding(D(3),D(3),D(3),D(3));
            cells.Add((cell,path));
            cell.Click+=(_,_)=>{
                try
                {
                    if(!HasFolderGrant(path)) throw new IOException();
                    using var uri=Uri.Parse(path)!;
                    ClipboardServiceManager.PrimaryClip=ClipData.NewUri(resolver,"蓝莓同步",uri);
                    session.ManualCopy();
                    foreach(var other in cells) other.Cell.Background=Round(Ice,10);
                    cell.Background=Round(Blue,10);
                    message.Text="已复制 · 可以继续选图";
                }
                catch(Exception){message.Text="图片不可用，请检查目录授权或缓存";}
            };
            cell.LongClick+=(_,e)=>{
                e.Handled=true;
                var record=engine.Quick.History.Items.FirstOrDefault(i=>i.Incoming && i.LocalPath==path);
                if(record!=null) HistoryDetails(record,()=>{});
                else PreviewImage(Uri.Parse(path)!,null);
            };
            Put(rowBox,cell,0,94,1,left:n%3==0?0:6);
        }
        for(int n=paths.Length;n%3!=0;n++) Put(rowBox,new View(this),0,94,1,left:6);
        _=Load();
        async Task Load()
        {
            foreach(var (cell,path) in cells)
            {
                if(stopped || !sheet.IsShowing) break;
                try
                {
                    var image=await Task.Run(()=>{
                        using var uri=Uri.Parse(path)!;
                        using var options=new BitmapFactory.Options{InJustDecodeBounds=true,InScaled=false};
                        using(var stream=resolver.OpenInputStream(uri)) BitmapFactory.DecodeStream(stream,null,options)?.Dispose();
                        int sample=1;
                        while(Math.Max(options.OutWidth,options.OutHeight)/sample>320) sample*=2;
                        options.InSampleSize=sample;options.InJustDecodeBounds=false;
                        using var input=resolver.OpenInputStream(uri);
                        return BitmapFactory.DecodeStream(input,null,options);
                    });
                    if(image==null) throw new IOException();
                    if(!sheet.IsShowing || stopped) {image.Dispose();break;}
                    loaded.Add(image);
                    cell.SetImageBitmap(image);
                }
                catch(Exception) { cell.SetImageResource(Android.Resource.Drawable.IcMenuGallery); }
            }
        }
    }
}
