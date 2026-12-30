using Android.Graphics;
using Android.Views;
using Android.Widget;
using Uri=Android.Net.Uri;

namespace Berry;

public sealed partial class MainActivity
{
    sealed class ClipScroll(MainActivity owner) : ScrollView(owner)
    {
        public override void OnWindowFocusChanged(bool hasFocus)
        {
            base.OnWindowFocusChanged(hasFocus);
            if(hasFocus) owner.CheckClipReturn();
        }
        protected override void OnMeasure(int widthMeasureSpec,int heightMeasureSpec)
        {
            int height=Math.Max(owner.D(118),Math.Min(owner.D(284),owner.root.Height-owner.D(466)));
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

    void PickClips(string? id) => PickClips(id,false);

    void PickClips(string? id,bool inbox)
    {
        if(id==null || session.Link(id) is not { } target) {PickDevice();return;}
        if(stopped || loop==null || editing || pairing || readingShare) return;
        if(clipPanel!=null) return;
        homeRead?.Cancel();
        var rootPanel=Box();
        var dialog=Sheet("剪贴板",rootPanel);
        var tabs=Box(true);
        Put(rootPanel,tabs);
        Action<bool> switchTab=null!;
        var outTab=ButtonText("发送",()=>switchTab(false));
        var inTab=ButtonText(clipBadge?"收到 •":"收到",()=>switchTab(true));
        Put(tabs,outTab,0,42,1);
        Put(tabs,inTab,0,42,1,left:6);
        var panel=Box();
        var received=Box();
        Put(rootPanel,panel,top:10);
        Put(rootPanel,received,top:2);
        var peer=PeerName(id);
        Put(panel,Text("发往 "+peer+" · 文字按勾选顺序换行合并",14,Ink,true));
        var controls=Box(true);
        Put(panel,controls,top:8);
        var includeHome=new Switch(this) {Text="回到首页也自动添加",TextSize=14,Checked=preferences.GetBoolean(CollectOnHome,false)};
        includeHome.SetTextColor(Ink);
        includeHome.CheckedChange+=(_,_)=>preferences.Edit()!.PutBoolean(CollectOnHome,includeHome.Checked)!.Apply();
        Put(panel,includeHome,Fill,40,top:4);
        var hint=Text("",12,Sub);
        Put(panel,hint,top:6);
        var rows=Box();
        var scroll=clipPanel=new ClipScroll(this);
        scroll.AddView(rows);
        Put(panel,scroll,Fill,Wrap,top:4);
        var selected=new List<ClipPiece>();
        var shown=new List<ClipPiece>();
        var current=new List<ClipPiece>();
        var thumbnails=new Dictionary<ClipPiece,Bitmap>();
        var stop=new CancellationTokenSource();
        var cancel=stop.Token;
        bool reading=false,readAgain=false,opened=false;
        Action? inboxRefresh=null;
        int expiryRevision=0;
        var send=ButtonText("",Send,true);
        Put(panel,send,Fill,48,top:10);
        TextView add=null!, clear=null!;
        add=ButtonText("添加当前剪贴板",()=>Read(false));
        clear=ButtonText("清空预览",()=>{clipRecents.Clear();selected.Clear();shown.Clear();current.Clear();Draw();});
        Put(controls,add,0,44,1.6f);
        Put(controls,clear,0,44,1,left:8);
        void Release(bool all)
        {
            rows.RemoveAllViews();
            foreach(var item in thumbnails.Keys.ToArray())
            {
                if(!all && shown.Contains(item)) continue;
                thumbnails[item].Dispose();
                thumbnails.Remove(item);
            }
        }
        dialog.DismissEvent+=(_,_)=>{
            clipPanel=null;
            refreshReceived=null;
            appendClip=null;
            stop.Cancel();
            stop.Dispose();
            Release(true);
        };
        void Toggle()
        {
            send.Text=ClipSelection.Caption(selected);
            send.Enabled=!reading && selected.Count>0;
            send.Alpha=send.Enabled ? 1 : .5f;
            add.Enabled=clear.Enabled=!reading;
        }
        void Draw()
        {
            Release(false);
            hint.Text=shown.Count==0 ? "复制文字或图片后切回这里，即可自动添加。" : "切回此页自动添加，勾选后发送。预览保留 5 分钟。";
            foreach(var item in shown)
            {
                var row=Box(true);
                row.SetGravity(GravityFlags.CenterVertical);
                row.SetPadding(D(4),D(6),D(10),D(6));
                var check=new CheckBox(this){Checked=selected.Contains(item),Clickable=false,Focusable=false};
                Put(row,check,42,44);
                if(thumbnails.TryGetValue(item,out var bmp))
                {
                    var image=new ImageView(this){ContentDescription="图片预览"};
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
        async void Read(bool automatic)
        {
            if(!dialog.IsShowing || stopped) return;
            if(reading){readAgain|=automatic;return;}
            reading=true;
            Toggle();
            try
            {
                var batch=await ReadClipBatch(automatic,cancel);
                if(cancel.IsCancellationRequested || stopped || batch==null) return;
                current.Clear();
                current.AddRange(batch.Current);
                shown.Clear();
                long bytes=0;
                foreach(var piece in current.Concat(clipRecents).Distinct())
                {
                    var size=piece.Image?.Length??0;
                    if(shown.Count>=ClipSelection.Limit || bytes+size>ClipPiece.MaxBytes) continue;
                    bytes+=size;
                    shown.Add(piece);
                }
                bool removed=selected.RemoveAll(c=>!shown.Contains(c))>0;
                // Reuse existing thumbnails across returns. Decode new ones off the UI thread.
                foreach(var item in shown.ToArray())
                {
                    if(item.Image is not { } data || thumbnails.ContainsKey(item)) continue;
                    try
                    {
                        var bmp=await Task.Run(()=>ClipPreview(data,out _),cancel);
                        if(cancel.IsCancellationRequested || stopped){bmp.Dispose();return;}
                        if(shown.Contains(item)) thumbnails.Add(item,bmp);
                        else bmp.Dispose();
                    }
                    catch(OperationCanceledException) {return;}
                    catch(Exception)
                    {
                        if(cancel.IsCancellationRequested || stopped) return;
                        shown.Remove(item);
                        current.Remove(item);
                        selected.Remove(item);
                    }
                }
                // A return can add a suggestion, but must never silently add to the send list.
                if(!automatic && current.Count>0 && !selected.Contains(current[0])) selected.Add(current[0]);
                Draw();
                if(removed) hint.Text="部分所选内容已过期或超出预览上限，请重新核对。";
                else if(batch.Note!="") hint.Text=batch.Note;
                scroll.ScrollTo(0,0);
                _=Expire();
            }
            finally
            {
                reading=false;
                if(!cancel.IsCancellationRequested && !stopped)
                {
                    Toggle();
                    if(readAgain)
                    {
                        readAgain=false;
                        if(quickResumed && scroll.HasWindowFocus) Read(true);
                    }
                }
            }
        }
        async Task Expire()
        {
            int revision=++expiryRevision;
            if(shown.Count==0) return;
            var remaining=shown.Min(c=>c.Created).AddMinutes(5)-DateTime.UtcNow;
            try { await Task.Delay((int)Math.Clamp(remaining.TotalMilliseconds+1,10,300000),cancel); }
            catch(OperationCanceledException){return;}
            if(stopped || cancel.IsCancellationRequested || revision!=expiryRevision) return;
            clipRecents.RemoveAll(ExpiredClip);
            shown.RemoveAll(ExpiredClip);
            selected.RemoveAll(ExpiredClip);
            current.RemoveAll(ExpiredClip);
            Draw();
            if(shown.Count>0) _=Expire();
        }
        void Send()
        {
            if(reading || selected.Count==0 || stopped || loop==null || editing) return;
            if(selected.Any(ExpiredClip))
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
        void ShowTab(bool incoming)
        {
            inbox=incoming;
            panel.Visibility=inbox?ViewStates.Gone:ViewStates.Visible;
            received.Visibility=inbox?ViewStates.Visible:ViewStates.Gone;
            ButtonStyle(outTab,inbox?Ice:Blue,inbox?Blue:White);
            ButtonStyle(inTab,inbox?Blue:Ice,inbox?White:Blue);
            appendClip=inbox?null:()=>Read(true);
            refreshReceived=null;
            if(inbox)
            {
                inTab.Text="收到";
                inboxRefresh??=BuildClipInbox(received,dialog,id);
                refreshReceived=inboxRefresh;
                refreshReceived();
            }
            else if(!opened){opened=true;Read(false);}
        }
        switchTab=ShowTab;
        ShowTab(inbox);
    }
}
