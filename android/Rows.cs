using Android.Graphics;
using Android.Views;
using Android.Widget;
using G = Android.Views.GravityFlags;
using LL = Android.Widget.LinearLayout;

namespace Berry;

public sealed partial class MainActivity
{
    static string Size(long n) => n switch
    {
        < 0 => "未知大小",
        < 1024 => $"{n} B",
        < 1048576 => $"{n / 1024d:0.#} KB",
        < 1073741824 => $"{n / 1048576d:0.##} MB",
        _ => $"{n / 1073741824d:0.##} GB"
    };

    static string Metadata(long size, long time) => Size(size) + (time is > 0 and < 253402300800000
        ? "  ·  " + DateTimeOffset.FromUnixTimeMilliseconds(time).LocalDateTime.ToString("yyyy/MM/dd HH:mm") : "");

    static (string Title, Color Color, string Action) Presentation(Row item)
    {
        if (item.Queued) return ("已排队", Blue, "查看详情");
        return item.Status switch
        {
            Status.Paused => ("已暂停", Sub, item.LocalBound ? "恢复同步" : "查看详情"),
            Status.Synced => ("已同步", Green, "查看详情"),
            Status.PcNew => ("电脑有更新", Blue, "更新到手机"),
            Status.PhoneNew => ("手机有更新", Orange, "发送到电脑"),
            Status.Conflict => ("双端冲突", Red, "解决冲突"),
            Status.Waiting when !item.LocalBound => ("手机未绑定", Violet, "下载 / 绑定"),
            Status.Waiting => ("电脑未绑定", Violet, "如何绑定"),
            Status.Missing when item.LocalMissing && item.RemoteMissing => ("两端文件缺失", Red, "重新绑定"),
            Status.Missing when item.LocalMissing => ("手机文件缺失", Orange, "恢复文件"),
            Status.Missing => ("电脑文件缺失", Orange, "恢复到电脑"),
            Status.Error => ("无法同步", Red, "查看原因"),
            _ => ("设备离线", Sub, "检查连接")
        };
    }

    sealed class RowsAdapter(MainActivity home) : BaseAdapter<GroupListItem>
    {
        GroupListItem[] items = [];
        public override int Count => items.Length;
        public override GroupListItem this[int position] => items[position];
        public override long GetItemId(int position) => position;
        public override int ViewTypeCount => 2;
        public override int GetItemViewType(int position) => items[position].File == null ? 1 : 0;
        Organizer? previous;
        bool searching;
        public void Update(GroupListItem[] rows, Organizer settings, bool search)
        {
            if (previous == settings && searching == search && rows.Length == items.Length && rows.Zip(items).All(pair => SameItem(pair.First, pair.Second))) return;
            previous = settings;
            searching = search;
            items = rows;
            NotifyDataSetChanged();
        }

        static bool SameItem(GroupListItem a, GroupListItem b) => a.Group == b.Group && a.Count == b.Count && a.Folded == b.Folded &&
            (a.File == null ? b.File == null : b.File != null && Same(a.File, b.File));

        // Avoid interrupting a gesture or updating every recycled view every five seconds.
        static bool Same(Row a, Row b) => a.Id == b.Id && a.Status == b.Status && a.Auto == b.Auto &&
            a.Queued == b.Queued && a.Name == b.Name && a.PcName == b.PcName && a.PhoneName == b.PhoneName &&
            a.LocalMissing == b.LocalMissing && a.RemoteMissing == b.RemoteMissing && a.DisplayPath == b.DisplayPath &&
            a.Message == b.Message && a.PcTime == b.PcTime && a.PhoneTime == b.PhoneTime &&
            a.PcSize == b.PcSize && a.PhoneSize == b.PhoneSize && a.LocalBound == b.LocalBound && a.RemoteBound == b.RemoteBound;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            var item = items[position];
            if (item.File == null)
            {
                var section = convertView?.Tag as SectionHolder ?? new SectionHolder(home);
                section.Display(item, searching);
                return section.Root;
            }
            var holder = convertView?.Tag as Holder ?? new Holder(home);
            holder.Display(item.File, item.Group != null);
            return holder.Root;
        }
    }

    sealed class SectionHolder : Java.Lang.Object
    {
        public readonly LL Root;
        readonly LL bar;
        readonly TextView title, arrow, count;
        string group = "";

        public SectionHolder(MainActivity home)
        {
            Root = home.Box();
            Root.Tag = this;
            Root.SetPadding(0, home.D(12), 0, 0);
            bar = home.Box(true);
            bar.SetGravity(G.CenterVertical);
            bar.SetPadding(home.D(10), 0, home.D(12), 0);
            bar.Background = home.Round(Ice, 10);
            bar.Focusable = true;
            bar.Click += (_, _) => home.ToggleGroup(group);
            arrow = home.Text("", 16, Blue, true, G.Center);
            title = home.Text("", 15, Ink, true);
            Ellipsis(title);
            count = home.Text("", 12, Sub);
            home.Put(bar, arrow, 20, Wrap);
            home.Put(bar, title, 0, Wrap, 1, left: 5);
            home.Put(bar, count, Wrap, Wrap, left: 8);
            home.Put(Root, bar, Fill, 46);
        }

        public void Display(GroupListItem item, bool searching)
        {
            group = item.Group!;
            string label = group == "" ? "未分组" : group;
            title.Text = label;
            count.Text = $"{item.Count} 个文件";
            arrow.Text = searching ? "" : item.Folded ? "▸" : "▾";
            bar.Clickable = bar.Focusable = !searching;
            bar.ContentDescription = $"{label}，{item.Count} 个文件" + (searching ? "" : item.Folded ? "，已收起，点按展开" : "，已展开，点按收起");
        }
    }

    sealed class Holder : Java.Lang.Object
    {
        public readonly LL Root;
        readonly TextView icon, name, info, status, alert, act, more;
        readonly Switch auto;
        readonly MainActivity home;
        Row row = null!;

        public Holder(MainActivity host)
        {
            home = host;
            Root = host.Box();
            Root.Tag = this;
            Root.SetPadding(0, host.D(10), 0, 0);
            var card = host.Box();
            card.Background = host.Round(White, 18);
            card.SetPadding(host.D(14), host.D(12), host.D(14), host.D(10));
            host.Put(Root, card);
            var top = host.Box(true);
            top.SetGravity(G.CenterVertical);
            icon = host.Text("", 11, Blue, true, G.Center);
            icon.Background = host.Round(Ice, 12);
            host.Put(top, icon, 44, 44);
            var names = host.Box();
            name = host.Text("", 16, Ink, true);
            info = host.Text("", 12, Sub);
            Ellipsis(name);
            Ellipsis(info);
            host.Put(names, name);
            host.Put(names, info, top: 2);
            host.Put(top, names, 0, Wrap, 1, left: 10);
            void More()
            {
                if (home.picking) home.TogglePick(row.Id);
                else home.Current(row.Id, home.Details);
            }
            more = host.ButtonText("•••", More);
            more.ContentDescription = "文件详情和更多操作";
            host.ButtonStyle(more, White, Sub);
            host.Put(top, more, 44, 44);
            top.Click += (_, _) => More();
            top.LongClick += (_, e) =>
            {
                e.Handled = true;
                home.picking = true;
                home.TogglePick(row.Id);
            };
            host.Put(card, top);
            var middle = host.Box(true);
            middle.SetGravity(G.CenterVertical);
            status = host.Text("", 13, Blue, true);
            host.Put(middle, status, 0, Wrap, 1);
            auto = new Switch(host) { Text = "自动同步", TextSize = 13, SwitchPadding = host.D(6) };
            auto.SetTextColor(Sub);
            auto.Click += async (_, _) =>
            {
                string id = row.Id;
                bool next = auto.Checked;
                if (home.editing || home.pairing) { auto.Checked = row.Auto; home.Notice("请等待当前操作完成"); return; }
                await home.Run("正在更新设置…", () => home.engine.SetAutoAsync(id, next));
                // Keep the user's choice during the write. Roll back only on failure, never on a recycled row.
                if (!home.stopped && row.Id == id && home.engine.Rows.FirstOrDefault(r => r.Id == id) is { } current)
                    auto.Checked = current.Auto;
            };
            host.Put(middle, auto, Wrap, 44);
            host.Put(card, middle, top: 3);
            middle.Click += (_, _) => More();
            alert = host.Text("", 13, Red);
            Ellipsis(alert, 2);
            host.Put(card, alert);
            act = host.ButtonText("", () => home.Current(row.Id, home.Primary));
            host.Put(card, act, Fill, 42, top: 4);
        }

        public void Display(Row item, bool nested)
        {
            row = item;
            Root.SetPaddingRelative(nested ? home.D(16) : 0, home.D(nested ? 6 : 10), 0, 0);
            string extension = System.IO.Path.GetExtension(row.Name).TrimStart('.').ToUpperInvariant();
            icon.Text = extension.Length is > 0 and <= 5 ? extension : "文件";
            var settings = home.engine.Organization;
            string group = settings.Group(row.Id);
            name.Text = (settings.Pinned(row.Id) ? "★  " : "") + row.Name;
            info.Text = (nested || group == "" ? "" : group + "  ·  ") + (row.LocalBound && !row.LocalMissing ? Metadata(row.PhoneSize, row.PhoneTime) :
                row.RemoteBound && !row.RemoteMissing ? "电脑  ·  " + Metadata(row.PcSize, row.PcTime) : "文件不可用");
            bool selected = home.picking && home.picked.Contains(row.Id);
            more.Text = home.picking ? selected ? "✓" : "□" : "•••";
            more.TextSize = home.picking ? 21 : 14;
            more.ContentDescription = home.picking ? (selected ? "取消选择 " : "选择 ") + row.Name : "文件详情和更多操作";
            home.ButtonStyle(more, selected ? Blue : home.picking ? Ice : White, selected ? White : home.picking ? Blue : Sub);
            act.Visibility = auto.Visibility = home.picking ? ViewStates.Gone : ViewStates.Visible;
            status.SetMinHeight(home.picking ? home.D(30) : 0);
            var state = Presentation(row);
            status.Text = "●  " + state.Title;
            status.SetTextColor(state.Color);
            auto.Enabled = row.Status != Status.Paused;
            auto.Checked = row.Auto;
            alert.Visibility = row.Message == "" ? ViewStates.Gone : ViewStates.Visible;
            alert.Text = row.Message;
            act.Text = state.Action;
            bool prominent = !row.Queued && (row.Status is Status.PcNew or Status.PhoneNew or Status.Conflict || !row.LocalBound);
            home.ButtonStyle(act, prominent ? row.Status == Status.Conflict ? Red : Blue : Ice, prominent ? White : Blue);
        }
    }
}
