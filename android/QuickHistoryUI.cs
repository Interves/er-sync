using Android.Views;
using Android.Widget;

namespace Berry;

public sealed partial class MainActivity
{
    void OpenHistory()
    {
        var history = engine.Quick.History;
        var items = history.Items;
        var index = new HistorySearch(items);
        var panel = Description(items.Length == 0 ? "暂无快传记录。" : $"本机最近 {items.Length} 条记录（最多 {QuickHistory.Limit} 条）\n" + QuickHistory.Totals(items, Size));
        var dialog = Sheet("快传历史", panel);
        if (history.StorageError) Put(panel, Text("本机记录读写失败，部分记录可能未保存。", 13, Red), top: 8);
        var search=new EditText(this){Hint="文件名、设备、日期或类型",TextSize=15};
        search.SetSingleLine(true);search.SetTextColor(Ink);search.SetHintTextColor(Sub);
        Put(panel,search,Fill,46,top:6);
        var status=Text("例如「办公 昨天 图片」",13,Sub);
        Put(panel,status);
        var actions=Box(true);
        Put(panel,actions,top:10);
        Put(actions,ButtonText("最近图片",()=>{dialog.Dismiss();RecentPictures();}),0,42,1);
        if (items.Length != 0 || history.StorageError)
        {
            var clear = ButtonText("清空历史记录", () => Confirm("清空快传历史？", "只清空本机记录，不删除文件，也不影响其他设备。", "确认清空", () =>
            {
                try { history.Clear(); session.Receipts.Clear(); dialog.Dismiss(); Notice("已清空本机快传记录，文件已保留"); }
                catch (Exception ex) { Problem("无法清空快传历史", ex.Message); }
            }, true));
            ButtonStyle(clear, Paper, Red);
            Put(actions, clear, 0, 42,1,left:8);
        }
        var list = Box();
        Put(panel, list);
        int start = 0;
        void More()
        {
            foreach (var item in items.Skip(start).Take(20))
            {
                var card = Box();
                card.Background = Round(Paper, 12);
                card.SetPadding(D(12), D(10), D(12), D(10));
                var title = Text(item.Name, 15, Ink, true);
                Ellipsis(title, 2);
                Put(card, title);
                Put(card, Text(HistoryCaption(item), 12, Sub), top: 5);
                card.Click += (_, _) => HistoryDetails(item, dialog.Dismiss);
                card.Focusable = true;
                Put(list, card, top: 8);
            }
            start = list.ChildCount;
        }
        TextView more=null!;
        more=ButtonText("显示更多",()=>{ More(); more.Visibility=start>=items.Length?ViewStates.Gone:ViewStates.Visible; });
        Put(panel,more,Fill,44,top:8);
        void Filter()
        {
            var term=search.Text??"";
            items=index.Filter(term);
            list.RemoveAllViews();start=0;More();
            more.Visibility=start>=items.Length?ViewStates.Gone:ViewStates.Visible;
            status.Text=term=="" ? "例如「办公 昨天 图片」" : $"找到 {items.Length} 条";
        }
        int revision=0;
        search.TextChanged+=async (_,_)=>{
            int request=++revision;
            if (!string.IsNullOrWhiteSpace(search.Text)) await Task.Delay(140);
            if (!stopped && dialog.IsShowing && request==revision) Filter();
        };
        Filter();
    }

    static string HistoryCaption(QuickRecord item) =>
        $"{item.Label}  ·  {Size(item.Size)}  ·  {item.Utc.ToLocalTime():yyyy/MM/dd HH:mm:ss}";

    Android.App.Dialog? receiptDialog;
    bool ShowReceipt(QuickRecord[] batch)
    {
        if (batch.Length == 0) return false;
        receiptDialog?.Dismiss();
        if (batch.Length == 1) HistoryDetails(batch[0], () => { }, true);
        else
        {
            var item0=batch[0];
            var source=item0.DeviceName=="" ? "" : item0.DeviceName+" · ";
            var panel = Description($"{source}已接收 {batch.Length} 个文件  ·  {Size(batch.Sum(item => item.Size))}\n{item0.Utc.ToLocalTime():yyyy/MM/dd HH:mm:ss}");
            if(item0.Stats.Milliseconds > 0) Put(panel,Text(item0.Stats.Timing(Size),13,Sub),top:4);
            var dialog = receiptDialog = Sheet("快传详情", panel);
            dialog.DismissEvent+=(_,_)=>{ if(receiptDialog==dialog) receiptDialog=null; };
            var pictures=batch.Where(i=>ImageCache.Image(i.Name)).Select(i=>i.LocalPath).ToArray();
            if(pictures.Length>1) Put(panel,ButtonText("缩略图选取复制",()=>RecentPictures(pictures)),Fill,46,top:10);
            foreach (var item in batch) Option(panel, dialog, item.Name+"  ·  "+Size(item.Size), () => HistoryDetails(item, () => { },true));
        }
        return true;
    }

    void HistoryDetails(QuickRecord item, Action closeList, bool fromNotice=false)
    {
        var panel = Description(item.Name + "\n" + HistoryCaption(item));
        if (item.Stats.Milliseconds > 0) Put(panel, Text(item.Stats.Summary(Size), 14, Blue), top: 8);
        var detail = Sheet("快传详情", panel);
        if(fromNotice)
        {
            receiptDialog=detail;
            detail.DismissEvent+=(_,_)=>{ if(receiptDialog==detail) receiptDialog=null; };
        }
        string path = item.LocalPath;
        if (path == "")
        {
            Put(panel, Text(item.Incoming ? "本次快传未保存本地文件。" : "来自系统分享或剪贴板，未保留副本。请重新分享或复制。", 14, Sub), top: 12);
            return;
        }
        try
        {
            var location = Text(Location(path), 14, Blue);
            location.SetTextIsSelectable(true);
            Put(panel, location, top: 10);
            if (CachedImages.Is(path))
            {
                if(!HasFolderGrant(path)) {Put(panel,Text("图片缓存已清理。",14,Sub),top:10);return;}
                Put(panel,Text("临时图片保留 7 天，可在预览中另存到相册。",13,Sub),top:8);
                Option(panel,detail,"永久保留到接收目录",()=>{ closeList(); KeepPicture(item); });
            }
            if (!HasFolderGrant(path))
            {
                Put(panel, Text("目录授权已失效。请先在文件选择器中重新授权。", 14, Red), top: 10);
                return;
            }
            if (item.Incoming) ReceivedImageButtons(panel, [path]);
            bool install = IsApk(path);
            Option(panel, detail, install ? "安装应用" : "打开文件", () => OpenFile(new Row { LocalPath = path, LocalBound = true }), primary: install);
            if (item.Incoming) LocateButtons(panel, [path]);
            else if(!CachedImages.Is(path)) Option(panel, detail, "打开所在文件夹", () => LocateFile(path, false));
            Option(panel, detail, item.Incoming ? "发送到当前设备" : "重新发送", () =>
            {
                closeList();
                ConfirmQuick([item.Name], () => engine.Quick.SendAsync([path]));
            }, primary: !install);
            Put(panel, Text("再次发送使用文件的当前版本，不建立绑定。", 13, Sub), top: 10);
        }
        catch (Exception) { Put(panel, Text("原文件位置不可用。", 14, Red), top: 10); }
    }

}
