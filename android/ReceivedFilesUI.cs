using Android.Views;
using Android.Widget;

namespace Berry;

public sealed partial class MainActivity
{
    void ManageReceivedFiles()
    {
        var panel=Box();
        var dialog=Sheet("文件管理",panel);
        var source=new CancellationTokenSource();
        var token=source.Token;
        dialog.DismissEvent+=(_,_)=>{source.Cancel();source.Dispose();};
        bool Open()=>!token.IsCancellationRequested && !stopped && dialogs.Contains(dialog);
        var summary=Text("正在核对本机接收记录…",15,Blue,true);
        Put(panel,summary);
        var search=new EditText(this){Hint="搜索文件名、后缀或设备",TextSize=15};
        search.SetSingleLine(true);
        Put(panel,search,top:6);
        var tabs=Box(true);
        var strip=new HorizontalScrollView(this){HorizontalScrollBarEnabled=false};
        strip.AddView(tabs);
        Put(panel,strip,top:4);
        var info=Text("",13,Sub);
        Put(panel,info,top:8);
        var actions=Box(true);
        Put(panel,actions,top:10);
        var picked=Text("",13,Blue,true);
        Put(actions,picked,0,Wrap,1);
        Action toggle=null!, delete=null!, next=null!;
        var select=ButtonText("全选",()=>toggle());
        Put(actions,select,64,42,left:4);
        var remove=ButtonText("删除",()=>delete());
        ButtonStyle(remove,Paper,Red);
        Put(actions,remove,64,42,left:6);
        var list=Box();
        Put(panel,list);
        var more=ButtonText("显示更多",()=>next());
        Put(panel,more,Fill,42,top:8);
        var clear=ButtonText("仅清空历史记录",()=>Confirm("清空快传历史？",
            "文件仍会保留。清空本机记录后，这里将无法再管理这些文件。","清空记录",()=>{
                try {engine.Quick.History.Clear();session.Receipts.Clear();dialog.Dismiss();Notice("已清空本机快传记录，文件已保留");}
                catch(Exception ex){Problem("无法清空快传历史",ex.Message);}
            },true));
        ButtonStyle(clear,White,Sub);
        Put(panel,clear,Fill,44,top:10);

        ReceivedList data=new([]);
        var buttons=new Dictionary<string,TextView>();
        string category="全部";
        bool working=false;
        int count=0,revision=0;
        void Selection()
        {
            picked.Text=data.Selection(Size);
            select.Text=data.Selected.Count>0 && data.Selected.Count==data.Visible.Length?"取消":"全选";
            select.Enabled=!working && data.Visible.Length>0;
            remove.Enabled=!working && data.Selected.Count>0;
            remove.Alpha=remove.Enabled?1f:.45f;
        }
        void Busy(bool value)
        {
            working=value;
            search.Enabled=clear.Enabled=more.Enabled=!value;
            foreach(var button in buttons.Values) button.Enabled=!value;
            Selection();
        }
        void More()
        {
            foreach(var file in data.Visible.Skip(count).Take(20))
            {
                var card=Box(true);
                card.SetGravity(GravityFlags.CenterVertical);
                card.SetPadding(D(6),D(9),D(9),D(9));
                var box=new CheckBox(this){Checked=data.Selected.Contains(file),Clickable=false,Focusable=false};
                var stack=Box();
                var title=Text(file.Record.Name,15,Ink,true);
                Ellipsis(title,2);
                Put(stack,title);
                Put(stack,Text(file.Detail(Size),12,Sub),top:4);
                Put(card,box,38,42);
                Put(card,stack,0,Wrap,1,left:3);
                card.Background=Round(box.Checked?Ice:Paper,12);
                card.Focusable=true;
                card.Click+=(_,_)=>{
                    if(working) return;
                    box.Checked=!box.Checked;
                    if(box.Checked) data.Selected.Add(file); else data.Selected.Remove(file);
                    card.Background=Round(box.Checked?Ice:Paper,12);
                    Selection();
                };
                Put(list,card,top:8);
                count++;
            }
            more.Visibility=count<data.Visible.Length?ViewStates.Visible:ViewStates.Gone;
        }
        void Render()
        {
            data.Filter(category,search.Text??"");
            foreach(var pair in buttons)
                ButtonStyle(pair.Value,pair.Key==category?Blue:Ice,pair.Key==category?White:Blue);
            info.Text=category=="重复"?$"内容相同的副本 {data.Visible.Length} 个，每组保留最新一份。":
                $"当前 {data.Visible.Length} 个 · {Size(data.Visible.Sum(f=>f.Size))}　点选文件进行管理";
            if(data.Files.Length==0) info.Text="暂无可管理的接收文件。已排除同步绑定、永久保留和无法核对的文件。";
            else if(data.Visible.Length==0 && category!="重复") info.Text="没有匹配的文件。";
            count=0;
            list.RemoveAllViews();
            More();
            Selection();
        }
        void ToggleAll()
        {
            if(data.Selected.Count==data.Visible.Length) data.Selected.Clear();
            else data.Selected.UnionWith(data.Visible);
            Render();
        }
        async Task Choose(string kind)
        {
            if(kind=="重复" && data.Copies==null)
            {
                Busy(true);
                info.Text="正在核对文件内容，关闭窗口可停止。";
                try {data.Copies=await Task.Run(()=>engine.Quick.FindCopies(data.Files,token),token);}
                catch(OperationCanceledException){return;}
                if(!Open()) return;
                Busy(false);
            }
            category=kind;
            data.Selected.Clear();
            Render();
        }
        async Task LoadFiles(string message="")
        {
            Busy(true);
            try {data=await Task.Run(()=>engine.Quick.ReceivedFiles(token),token);}
            catch(OperationCanceledException){return;}
            if(!Open()) return;
            summary.Text=data.Summary(Size);
            buttons.Clear();
            tabs.RemoveAllViews();
            foreach(var kind in new[]{"全部","重复"}.Concat(data.Categories))
            {
                var button=ButtonText(kind,()=>_ = Choose(kind));
                buttons.Add(kind,button);
                Put(tabs,button,Wrap,40,left:kind=="全部"?0:6);
            }
            strip.ScrollTo(0,0);
            category="全部";
            Busy(false);
            Render();
            if(message!="") info.Text=message;
        }
        void Remove()
        {
            var files=data.Visible.Where(data.Selected.Contains).ToArray();
            if(files.Length==0 || working) return;
            Confirm("确认删除文件？",ReceivedFile.ConfirmRemoval(files,Size),"永久删除",async ()=>{
                if(!Open()) return;
                Busy(true);
                info.Text="正在核对并删除选中的文件…";
                int done=await engine.DeleteReceivedAsync(files);
                if(Open()) await LoadFiles(ReceivedList.Result(done,files.Length));
            },true);
        }
        search.TextChanged+=async (_,_)=>{
            int request=++revision;
            if(!string.IsNullOrEmpty(search.Text)) await Task.Delay(120);
            if(request==revision && !working && Open()) Render();
        };
        toggle=ToggleAll;
        delete=Remove;
        next=More;
        _=LoadFiles();
    }
}
