using Android.Graphics;
using Android.Views;
using Android.Widget;
using Uri=Android.Net.Uri;

namespace Berry;

public sealed partial class MainActivity
{
    // Android exposes only the current ClipData. Keep only explicitly previewed
    // selections, in this activity's memory. Never subscribe to global changes.
    readonly List<ClipPiece> clipRecents = new();

    static async Task ForgetOldClips(List<ClipPiece> items)
    {
        await Task.Delay(TimeSpan.FromMinutes(5));
        items.RemoveAll(item=>DateTime.UtcNow-item.Created>=TimeSpan.FromMinutes(5));
    }

    sealed class ClipScroll(MainActivity owner) : ScrollView(owner)
    {
        protected override void OnMeasure(int widthMeasureSpec,int heightMeasureSpec)
        {
            int height=Math.Max(owner.D(118),Math.Min(owner.D(284),owner.root.Height-owner.D(386)));
            base.OnMeasure(widthMeasureSpec,MeasureSpec.MakeMeasureSpec(height,MeasureSpecMode.AtMost));
        }
    }

    static Bitmap ClipPreview(byte[] data,out string extension)
    {
        using var options=new BitmapFactory.Options{InJustDecodeBounds=true,InScaled=false};
        BitmapFactory.DecodeByteArray(data,0,data.Length,options)?.Dispose();
        extension=ImageExtension(options.OutMimeType) ?? throw new IOException("无法识别图片格式");
        int width=options.OutWidth, height=options.OutHeight;
        if(width<=0 || height<=0 || (long)width*height>48000000 || Math.Max(width,height)>16384)
            throw new IOException("图片尺寸不支持，请用快传发送");
        int sample=1;
        while(Math.Max(width,height)/sample>256) sample*=2;
        options.InJustDecodeBounds=false;
        options.InSampleSize=sample;
        return BitmapFactory.DecodeByteArray(data,0,data.Length,options) ?? throw new IOException("无法预览图片");
    }

    ClipPiece ReadPickerImage(Uri uri,CancellationToken stop)
    {
        using var stream=ContentResolver!.OpenInputStream(uri) ?? throw new IOException("图片无法读取");
        using var data=new MemoryStream();
        var buffer=new byte[65536];
        int read;
        while((read=stream.Read(buffer,0,buffer.Length))>0)
        {
            stop.ThrowIfCancellationRequested();
            if(data.Length+read>ClipPiece.MaxBytes) throw new IOException("图片超过 32 MiB，请用快传发送");
            data.Write(buffer,0,read);
        }
        var bytes=data.ToArray();
        using var preview=ClipPreview(bytes,out var extension);
        return new ClipPiece(bytes,extension);
    }

    void PickClips(string? id)
    {
        if(id==null || session.Link(id) is not { } target) {PickDevice();return;}
        if(stopped || loop==null || editing || pairing || readingShare) return;
        var panel=Box();
        var dialog=Sheet("发送剪贴板",panel);
        var peer=PeerName(id);
        Put(panel,Text("发往 "+peer+" · 文字按勾选顺序换行合并",14,Ink,true));
        var controls=Box(true);
        Put(panel,controls,top:8);
        var hint=Text("",12,Sub);
        Put(panel,hint,top:6);
        var rows=Box();
        var scroll=new ClipScroll(this);
        scroll.AddView(rows);
        Put(panel,scroll,Fill,Wrap,top:4);
        var selected=new List<ClipPiece>();
        var shown=new List<ClipPiece>();
        var current=new List<ClipPiece>();
        var loaded=new List<(ImageView,Bitmap)>();
        var stop=new CancellationTokenSource();
        var cancel=stop.Token;
        bool reading=false;
        int expiryRevision=0;
        var send=ButtonText("",Send,true);
        Put(panel,send,Fill,48,top:10);
        TextView add=null!, clear=null!;
        add=ButtonText("添加当前剪贴板",Read);
        clear=ButtonText("清空预览",()=>{clipRecents.Clear();selected.Clear();shown.Clear();current.Clear();Draw();});
        Put(controls,add,0,44,1.6f);
        Put(controls,clear,0,44,1,left:8);
        void Release()
        {
            foreach(var (view,bmp) in loaded) {view.SetImageDrawable(null);bmp.Dispose();}
            loaded.Clear();
        }
        dialog.DismissEvent+=(_,_)=>{stop.Cancel();stop.Dispose();Release();};
        void Toggle()
        {
            send.Text=ClipSelection.Caption(selected);
            send.Enabled=!reading && selected.Count>0;
            send.Alpha=send.Enabled ? 1 : .5f;
            add.Enabled=clear.Enabled=!reading;
        }
        void Draw()
        {
            Release();
            rows.RemoveAllViews();
            hint.Text=shown.Count==0 ? "请先复制文字或图片，再点添加。" : "只保留主动预览的内容，5 分钟后清除。";
            foreach(var item in shown)
            {
                var row=Box(true);
                row.SetGravity(GravityFlags.CenterVertical);
                row.SetPadding(D(4),D(6),D(10),D(6));
                var check=new CheckBox(this){Checked=selected.Contains(item),Clickable=false,Focusable=false};
                Put(row,check,42,44);
                if(item.Image is { } bytes)
                {
                    var image=new ImageView(this){ContentDescription="图片预览"};
                    var bmp=ClipPreview(bytes,out _);
                    loaded.Add((image,bmp));
                    image.SetImageBitmap(bmp);
                    image.SetScaleType(ImageView.ScaleType.FitCenter);
                    Put(row,image,74,64);
                }
                var body=Box();
                var title=Text(item.Picture?"图片  ·  "+Size(item.Image!.Length):item.Preview,14,Ink);
                Ellipsis(title,3);
                Put(body,title);
                Put(body,Text(current.Contains(item)?"当前剪贴板":"最近预览",12,Sub),top:3);
                Put(row,body,0,Wrap,1,left:item.Picture?8:0);
                void Mark()=>row.Background=Round(check.Checked ? Ice : Paper,10);
                Mark();
                row.Focusable=true;
                row.Click+=(_,_)=>{
                    if(reading) return;
                    check.Checked=!check.Checked;
                    if(check.Checked) selected.Add(item); else selected.Remove(item);
                    Mark(); Toggle();
                };
                Put(rows,row,top:6);
            }
            Toggle();
        }
        async void Read()
        {
            if(reading || !dialog.IsShowing || stopped) return;
            reading=true;
            Toggle();
            string note="";
            var now=DateTime.UtcNow;
            clipRecents.RemoveAll(item=>now-item.Created>=TimeSpan.FromMinutes(5));
            shown.RemoveAll(item=>!clipRecents.Contains(item));
            selected.RemoveAll(item=>!shown.Contains(item));
            current.Clear();
            try
            {
                var clip=ClipboardServiceManager.PrimaryClip;
                if(clip==null) note="剪贴板为空或当前无法读取。";
                bool sensitive=clip?.Description?.Extras?.GetBoolean("android.content.extra.IS_SENSITIVE",false)==true;
                if (clip!=null)
                {
                    if(clip.ItemCount>ClipSelection.Limit) note="仅显示前 20 项。";
                    for(int i=0;i<Math.Min(clip.ItemCount,ClipSelection.Limit);i++)
                    {
                        var part=clip.GetItemAt(i);
                        ClipPiece candidate;
                        try
                        {
                            if(!string.IsNullOrWhiteSpace(part?.Text)) candidate=new ClipPiece(part!.Text!);
                            else if(part?.Uri is { } uri && HasImageGrant(uri) && clip.Description?.HasMimeType("image/*")==true)
                                candidate=await Task.Run(()=>ReadPickerImage(uri,cancel),cancel);
                            else {note="部分内容不支持，请从相册或文件快传发送。";continue;}
                        }
                        catch(Exception) { if(cancel.IsCancellationRequested) return;note="部分内容无法预览，请改用文件快传。"; continue; }
                        if(cancel.IsCancellationRequested || stopped) return;
                        var previous=clipRecents.FirstOrDefault(c=>c.Same(candidate));
                        if(previous!=null) clipRecents.Remove(previous);
                        var piece=previous??candidate;
                        if(current.Sum(p=>(long)(p.Image?.Length??0))+(piece.Image?.Length??0)>ClipPiece.MaxBytes)
                        {note="本批图片合计超过 32 MiB，请分批选择。";break;}
                        if(current.Contains(piece)) continue;
                        current.Add(piece);
                        if(!sensitive) clipRecents.Insert(0,piece);
                        if(current.Count==1 && !selected.Contains(piece)) selected.Add(piece);
                    }
                }
            }
            catch(Exception) {note="无法读取当前剪贴板。";}
            finally {reading=false;}
            if(cancel.IsCancellationRequested || stopped) return;
            shown.Clear();
            long size=0;
            foreach(var piece in current.Concat(clipRecents).Distinct().ToArray())
            {
                if(shown.Count>=ClipSelection.Limit || size+(piece.Image?.Length??0)>ClipPiece.MaxBytes)
                { clipRecents.Remove(piece);note="最多预览 20 项，图片合计不超过 32 MiB。";continue; }
                size+=piece.Image?.Length??0;
                shown.Add(piece);
            }
            selected.RemoveAll(c=>!shown.Contains(c));
            Draw();
            if(note!="") hint.Text=note;
            scroll.ScrollTo(0,0);
            if(clipRecents.Count>0) _=ForgetOldClips(clipRecents);
            _=Expire();
        }
        async Task Expire()
        {
            int revision=++expiryRevision;
            if(shown.Count==0) return;
            var remaining=shown.Min(c=>c.Created).AddMinutes(5)-DateTime.UtcNow;
            try { await Task.Delay(remaining.TotalMilliseconds>0 ? remaining : TimeSpan.FromMilliseconds(10),cancel); }
            catch(OperationCanceledException){return;}
            if(stopped || cancel.IsCancellationRequested || revision!=expiryRevision) return;
            bool Old(ClipPiece c)=>DateTime.UtcNow-c.Created>=TimeSpan.FromMinutes(5);
            clipRecents.RemoveAll(Old);
            shown.RemoveAll(Old);
            selected.RemoveAll(Old);
            current.RemoveAll(Old);
            Draw();
            if(shown.Count>0) _=Expire();
        }
        void Send()
        {
            if(reading || selected.Count==0 || stopped || loop==null || editing) return;
            if(selected.Any(piece=>DateTime.UtcNow-piece.Created>=TimeSpan.FromMinutes(5)))
            {hint.Text="部分预览已过期，请重新添加。";return;}
            var items=selected.ToArray();
            dialog.Dismiss();
            _=Run("正在发送剪贴板…",async ()=>{
                await ClipSelection.Send(engine,id,items,()=>!stopped && session.Link(id)==target && PeerName(id)==peer);
                if(stopped) return;
                RefreshClipboard();
                UpdateQuick();
                if(!Book.Online(id,Connected)) Notice("等待 "+peer+" 上线");
            },false);
        }
        Read();
    }
}
