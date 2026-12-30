using Android.Views;
using Android.Widget;

namespace Berry;

public sealed partial class MainActivity
{
    // Intercept only a downward drag that began at the top. Until then, the
    // list owns taps, long presses, switches and ordinary scrolling.
    sealed class RefreshPanel : FrameLayout
    {
        readonly MainActivity home;
        readonly ScrollView placeholder;
        readonly LinearLayout banner;
        readonly ProgressBar spinner;
        readonly TextView label;
        readonly int slop, threshold;
        float startX, startY;
        bool tracking, pulling, armed, refreshing;

        public RefreshPanel(MainActivity activity, ScrollView emptyView) : base(activity)
        {
            home = activity;
            placeholder = emptyView;
            slop = ViewConfiguration.Get(activity)!.ScaledTouchSlop;
            threshold = home.D(76);
            AddView(emptyView, Fill, Fill);
            AddView(home.files, Fill, Fill);
            banner = home.Box(true);
            banner.SetGravity(GravityFlags.Center);
            banner.SetPadding(home.D(16), 0, home.D(16), 0);
            banner.Background = home.Round(White, 22);
            banner.Elevation = home.D(4);
            spinner = new ProgressBar(home) { Visibility = ViewStates.Gone,
                IndeterminateTintList = Android.Content.Res.ColorStateList.ValueOf(Blue) };
            home.Put(banner, spinner, 18, 18);
            label = home.Text("", 14, Blue, true, GravityFlags.Center);
            home.Put(banner, label, Wrap, Wrap, left: 4);
            AddView(banner, new LayoutParams(Wrap, home.D(42), GravityFlags.Top | GravityFlags.CenterHorizontal));
            HideBanner();
        }

        bool AtTop => !(home.files.Visibility == ViewStates.Visible ? (View)home.files : placeholder).CanScrollVertically(-1);

        public override bool OnInterceptTouchEvent(MotionEvent? e)
        {
            if (e == null) return false;
            if (e.ActionMasked == MotionEventActions.Down)
            {
                if (pulling) HideBanner();
                tracking = !refreshing && AtTop;
                startX = e.GetX();
                startY = e.GetY();
            }
            else if (e.ActionMasked == MotionEventActions.Move) return TrackPull(e);
            else tracking = false;
            return false;
        }

        bool TrackPull(MotionEvent e)
        {
            if (!tracking) return false;
            float dy = e.GetY() - startY;
            if (!pulling)
            {
                if (dy < -slop || Math.Abs(e.GetX() - startX) > Math.Max(slop, dy) || !AtTop || e.PointerCount != 1)
                {
                    tracking = false;
                    return false;
                }
                if (dy <= slop) return false;
                pulling = true;
                banner.Visibility = ViewStates.Visible;
                label.Text = "↓  下拉刷新";
            }
            bool ready = dy >= threshold;
            if (ready != armed) label.Text = ready ? "↑  松开刷新" : "↓  下拉刷新";
            armed = ready;
            banner.TranslationY = Math.Clamp(dy / threshold, 0, 1.25f) * home.D(60) - home.D(46);
            return true;
        }

        public override bool OnTouchEvent(MotionEvent? e)
        {
            if (e == null || !tracking) return false;
            switch (e.ActionMasked)
            {
                case MotionEventActions.Move: TrackPull(e); break;
                case MotionEventActions.Up when pulling && armed && e.GetY() - startY >= threshold:
                    tracking = pulling = armed = false;
                    _ = Refresh();
                    break;
                case MotionEventActions.Down: break;
                default: HideBanner(); break;
            }
            return true;
        }

        void HideBanner()
        {
            tracking = pulling = armed = false;
            spinner.Visibility = banner.Visibility = ViewStates.Gone;
        }

        async Task Refresh()
        {
            if (home.loop == null || home.stopped) { HideBanner(); return; }
            var stop = home.loop.Token;
            refreshing = true;
            banner.TranslationY = home.D(14);
            label.Text = "正在刷新…";
            spinner.Visibility = ViewStates.Visible;
            try
            {
                var minimum = Task.Delay(380, stop);
                bool checkedFiles = false;
                home.Book.RetryOffline();
                await home.Run("", async () =>
                {
                    await home.engine.RefreshAsync();
                    checkedFiles = true;
                });
                await minimum;
                if (!checkedFiles || stop.IsCancellationRequested) return;
                spinner.Visibility = ViewStates.Gone;
                label.Text = home.peer == null ? "已刷新手机文件 · 未配对" :
                    home.Connected ? "✓  已刷新" : "已刷新手机文件 · 电脑离线";
                await Task.Delay(1000, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally
            {
                refreshing = false;
                if (!home.stopped) HideBanner();
            }
        }
    }
}
