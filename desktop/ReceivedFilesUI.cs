using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Berry;

public partial class MainWindow
{
    void ManageReceivedFiles()
    {
        var sheet = new Sheet(this, "文件管理") { Width=560 };
        using var source = new CancellationTokenSource();
        var token = source.Token;
        sheet.Closed += (_,_) => source.Cancel();
        var summary = sheet.Note("正在核对本机接收记录…");
        summary.Foreground = (Brush)FindResource("Blue");
        summary.FontSize = 15;
        var input=sheet.Add(new Grid {Margin=new Thickness(0,5,0,6)});
        var search = new TextBox { Padding=new Thickness(10,7,10,7),
            BorderBrush=(Brush)FindResource("Line"), ToolTip="搜索文件名、后缀或设备" };
        input.Children.Add(search);
        var hint=new TextBlock {Text="搜索文件名、后缀或设备",Foreground=(Brush)FindResource("Sub"),
            Margin=new Thickness(13,0,0,0),VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
        input.Children.Add(hint);
        var tabs = sheet.Add(new WrapPanel());
        var info = sheet.Note("可按文件名、后缀或设备搜索。");
        var row = sheet.Add(new DockPanel {Margin=new Thickness(0,3,0,6)});
        var select = new Button { Style=(Style)FindResource("Action"), Content="全选结果" };
        DockPanel.SetDock(select,Dock.Right);
        row.Children.Add(select);
        var picked = new TextBlock {VerticalAlignment=VerticalAlignment.Center, Foreground=(Brush)FindResource("Blue")};
        row.Children.Add(picked);
        var list = new StackPanel();
        var scroll = sheet.Add(new ScrollViewer { MaxHeight=268, Content=list, VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        var remove = sheet.Command("删除所选文件",stay:true);
        remove.Foreground=Brushes.Firebrick;
        var clear = sheet.Command("仅清空历史记录",stay:true);
        clear.Style=(Style)FindResource("Plain");
        ReceivedList data = new([]);
        string category="全部";
        bool working=false;

        void Selection()
        {
            picked.Text=data.Selection(FileView.Size);
            select.Content=data.Selected.Count>0 && data.Selected.Count==data.Visible.Length ? "取消全选" : "全选结果";
            select.IsEnabled=!working && data.Visible.Length>0;
            remove.IsEnabled=!working && data.Selected.Count>0;
            remove.Content=data.Selected.Count==0 ? "删除所选文件" : $"删除所选文件（{data.Selected.Count}）";
        }
        void Busy(bool value)
        {
            working=value;
            search.IsEnabled=tabs.IsEnabled=clear.IsEnabled=scroll.IsEnabled=!value;
            Selection();
        }
        void Render()
        {
            data.Filter(category,search.Text);
            list.Children.Clear();
            scroll.ScrollToTop();
            foreach(Button b in tabs.Children)
                b.Style=(Style)FindResource((string)b.Tag==category ? "Primary" : "Action");
            info.Text=category=="重复" ? $"内容相同的副本 {data.Visible.Length} 个，每组保留最新一份。" :
                $"当前 {data.Visible.Length} 个 · {FileView.Size(data.Visible.Sum(f=>f.Size))}";
            if(data.Files.Length==0) info.Text="暂无可管理的接收文件。同步绑定、永久保留和无法核对的文件已排除。";
            else if(data.Visible.Length==0 && category!="重复") info.Text="没有匹配的文件。";
            int count=0;
            void More()
            {
                foreach(var file in data.Visible.Skip(count).Take(24))
                {
                    var item=new StackPanel{Width=425};
                    item.Children.Add(new TextBlock{Text=file.Record.Name,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis});
                    item.Children.Add(new TextBlock{Text=file.Detail(FileView.Size),Style=(Style)FindResource("Small"),
                        Margin=new Thickness(0,3,0,0),TextTrimming=TextTrimming.CharacterEllipsis});
                    var box=new CheckBox {Content=item,IsChecked=data.Selected.Contains(file),VerticalContentAlignment=VerticalAlignment.Center,
                        Padding=new Thickness(9,0,0,0),Margin=new Thickness(10,8,6,8),ToolTip=file.Location};
                    box.Click+=(_,_)=>{ if(box.IsChecked==true) data.Selected.Add(file); else data.Selected.Remove(file); Selection(); };
                    list.Children.Add(new Border { Child=box, Background=Brushes.White,CornerRadius=new CornerRadius(8), Margin=new Thickness(0,0,0,5) });
                    count++;
                }
                if(count>=data.Visible.Length) return;
                var more=new Button{Content="显示更多"};
                more.Click+=(_,_)=>{list.Children.Remove(more);More();};
                list.Children.Add(more);
            }
            More();
            Selection();
        }
        async Task Choose(string kind)
        {
            if(kind=="重复" && data.Copies==null)
            {
                Busy(true);
                info.Text="正在核对文件内容，关闭窗口可停止。";
                try { data.Copies=await Task.Run(()=>engine.Quick.FindCopies(data.Files,token),token); }
                catch(OperationCanceledException) { return; }
                if(token.IsCancellationRequested) return;
                Busy(false);
            }
            category=kind;
            data.Selected.Clear();
            Render();
        }
        async Task LoadFiles(string message="")
        {
            Busy(true);
            try { data=await Task.Run(()=>engine.Quick.ReceivedFiles(token),token); }
            catch(OperationCanceledException) { return; }
            if(token.IsCancellationRequested) return;
            tabs.Children.Clear();
            summary.Text=data.Summary(FileView.Size);
            foreach(var kind in new[]{"全部","重复"}.Concat(data.Categories))
            {
                var button=new Button{Content=kind,Tag=kind,MinWidth=0,Width=57,FontSize=13,Padding=new Thickness(4,5,4,5),Margin=new Thickness(0,3,5,3)};
                button.Click+=async (_,_)=>await Choose(kind);
                tabs.Children.Add(button);
            }
            category="全部";
            Busy(false);
            Render();
            if(message!="") info.Text=message;
        }
        search.TextChanged+=(_,_)=>{
            hint.Visibility=search.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;
            if(!working) Render();
        };
        select.Click+=(_,_)=>{
            if(data.Selected.Count==data.Visible.Length) data.Selected.Clear();
            else data.Selected.UnionWith(data.Visible);
            Render();
        };
        remove.Click+=async (_,_)=>{
            var files=data.Visible.Where(data.Selected.Contains).ToArray();
            if(files.Length==0) return;
            var confirm=new Sheet(sheet,"确认删除文件") { Width=500 };
            confirm.Note(ReceivedFile.ConfirmRemoval(files,FileView.Size));
            bool yes=false;
            confirm.Command("永久删除",()=>yes=true).Foreground=Brushes.Firebrick;
            confirm.Command("取消");
            confirm.ShowDialog();
            if(!yes || token.IsCancellationRequested) return;
            Busy(true);
            info.Text="正在核对并删除选中的文件…";
            int done=await engine.DeleteReceivedAsync(files);
            if(!token.IsCancellationRequested) await LoadFiles(ReceivedList.Result(done,files.Length));
        };
        clear.Click+=(_,_)=>{
            if(MessageBox.Show(sheet,"清空本机全部快传记录？文件仍保留，清空后这里将无法再管理这些文件。",
                "清空历史记录",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            try { engine.Quick.History.Clear(); sheet.Close(); Report("已清空本机快传记录，文件已保留。"); }
            catch(Exception ex){ MessageBox.Show(sheet,ex.Message,"无法清空快传历史"); }
        };
        sheet.Loaded+=async (_,_)=>await LoadFiles();
        sheet.ShowDialog();
    }
}
