using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Maxxing.Services;

namespace Maxxing;

public partial class MainWindow
{
    // ==================== 交互层统一入口（v3.3.15） ====================

    private bool _interactionReady;
    private readonly Dictionary<TextBlock, DispatcherTimer> _counterTimers = new();

    private void InitInteractionLayer()
    {
        if (_interactionReady) return;
        _interactionReady = true;
        UpdateTimeRangePill(animate: false);
        UpdateTodoProgressCard(animate: false);
    }

    // ==================== 使用时长：滑动选项指示器 ====================

    private void UpdateTimeRangePill(bool animate)
    {
        if (TimeRangePillShift == null) return;
        int index = TimeRangeWeek?.IsChecked == true ? 1 : (TimeRangeAll?.IsChecked == true ? 2 : 0);
        double target = index * 64;
        if (!animate || !IsLoaded)
        {
            TimeRangePillShift.BeginAnimation(TranslateTransform.XProperty, null);
            TimeRangePillShift.X = target;
            return;
        }
        double from = TimeRangePillShift.X;
        if (Math.Abs(from - target) < 0.5) return;
        TimeRangePillShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    // ==================== 总览：统计卡点击直达 ====================

    private void OverviewStatCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        string tag = fe.Tag as string ?? "";
        switch (tag)
        {
            case "Verified":
            case "Uncertain":
                if (NavVerified != null) NavVerified.IsChecked = true;
                ShowPage(PageVerified);
                break;
            case "Green":
                if (NavGreen != null) NavGreen.IsChecked = true;
                ShowPage(PageGreen);
                break;
        }
        e.Handled = true;
    }

    // ==================== 总览：扫描完成动效与数字滚动 ====================

    private int _shownVerified = -1;
    private int _shownUncertain = -1;
    private int _shownPortable = -1;
    private int _shownInstalled = -1;

    private void UpdateOverviewStatsAnimated(int verified, int uncertain, int portable, int installed)
    {
        bool changed = verified != _shownVerified || uncertain != _shownUncertain
                       || portable != _shownPortable || installed != _shownInstalled;
        bool animate = _interactionReady && changed && IsLoaded;
        int oldVerified = _shownVerified;
        int oldUncertain = _shownUncertain;
        int oldPortable = _shownPortable;
        int oldInstalled = _shownInstalled;
        if (TxtHeroNumber != null)
        {
            if (!animate) TxtHeroNumber.Text = verified.ToString(CultureInfo.InvariantCulture);
            else AnimateCounterText(TxtHeroNumber, oldVerified < 0 ? 0 : oldVerified, verified, 560);
        }
        _shownVerified = verified;
        SetCounterText(TxtStatVerified, oldVerified, verified, animate);
        SetCounterText(TxtStatUncertain, oldUncertain, uncertain, animate);
        SetCounterText(TxtStatPortable, oldPortable, portable, animate);
        if (TxtStatInstalled != null)
        {
            if (!animate) TxtStatInstalled.Text = installed.ToString(CultureInfo.InvariantCulture);
            else AnimateCounterText(TxtStatInstalled, oldInstalled < 0 ? 0 : oldInstalled, installed, 500);
        }
        _shownUncertain = uncertain;
        _shownPortable = portable;
        _shownInstalled = installed;
    }

    private void SetCounterText(TextBlock? tb, int fromValue, int target, bool animate)
    {
        if (tb == null) return;
        if (!animate)
        {
            StopCounterTimer(tb);
            tb.Text = target.ToString(CultureInfo.InvariantCulture);
            return;
        }
        AnimateCounterText(tb, fromValue < 0 ? 0 : fromValue, target, 520);
    }

    private void AnimateCounterText(TextBlock tb, int from, int to, int durationMs)
    {
        StopCounterTimer(tb);
        if (from == to)
        {
            tb.Text = to.ToString(CultureInfo.InvariantCulture);
            return;
        }
        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            double p = Math.Clamp(sw.Elapsed.TotalMilliseconds / durationMs, 0, 1);
            double eased = 1 - Math.Pow(1 - p, 3);
            int val = (int)Math.Round(from + (to - from) * eased);
            tb.Text = val.ToString(CultureInfo.InvariantCulture);
            if (p >= 1)
            {
                tb.Text = to.ToString(CultureInfo.InvariantCulture);
                timer.Stop();
                _counterTimers.Remove(tb);
            }
        };
        _counterTimers[tb] = timer;
        timer.Start();
    }

    private void StopCounterTimer(TextBlock tb)
    {
        if (_counterTimers.TryGetValue(tb, out var existing))
        {
            existing.Stop();
            _counterTimers.Remove(tb);
        }
    }

    private void PlayOverviewScanCelebration()
    {
        if (PageOverview?.Visibility != Visibility.Visible || WindowState == WindowState.Minimized) return;
        if (HeroPulseRing == null || HeroPulseScale == null) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        HeroPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.72, 1.18, TimeSpan.FromMilliseconds(620)) { EasingFunction = ease });
        HeroPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.72, 1.18, TimeSpan.FromMilliseconds(620)) { EasingFunction = ease });
        var keys = new DoubleAnimationUsingKeyFrames();
        keys.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
        keys.KeyFrames.Add(new EasingDoubleKeyFrame(0.55, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(70))));
        keys.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(680))));
        HeroPulseRing.BeginAnimation(OpacityProperty, keys);
        // 三张统计卡依次弹一下
        var cards = new[] { TxtStatVerified, TxtStatUncertain, TxtStatPortable };
        for (int i = 0; i < cards.Length; i++)
        {
            if (cards[i]?.Parent is not FrameworkElement parent) continue;
            if (parent.RenderTransform is not ScaleTransform st)
            {
                st = new ScaleTransform(1, 1);
                parent.RenderTransform = st;
                parent.RenderTransformOrigin = new Point(0.5, 0.5);
            }
            var delay = TimeSpan.FromMilliseconds(60 + i * 55);
            var pop = new DoubleAnimationUsingKeyFrames { BeginTime = delay };
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.045, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110))));
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(280))));
            st.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, pop.Clone());
        }
    }

    // ==================== 待办：今日进度环与完成粒子 ====================

    private double _todoProgressShown = -1;
    private double _todoProgressTarget;
    private double _todoProgressAnimFrom;
    private DispatcherTimer? _todoProgressAnimTimer;

    /// <summary>由 RenderTodoAll 调用；也会在首次加载时把进度环从 0 滚到当前值。</summary>
    private void UpdateTodoProgressCard(bool animate = true)
    {
        if (TxtTodoProgressLine == null || TodoProgressArc == null || PageTodo == null) return;
        var snap = TodoRhythm.TodayProgress(_todoData, DateTime.Now);
        if (TxtTodoProgressTitle != null)
            TxtTodoProgressTitle.Text = snap.Total == 0 ? "今天还没有任务" : (snap.AllDone ? "今日清单清零" : (snap.Done == 0 ? "今天慢慢来" : "今天进行中"));
        TxtTodoProgressLine.Text = snap.Total == 0 ? "0 / 0" : $"{snap.Done} / {snap.Total} 已完成";
        if (TxtTodoProgressSub != null)
            TxtTodoProgressSub.Text = snap.Total == 0 ? "记一笔，给今天一点节奏"
                : (snap.AllDone ? "漂亮，剩下的时间留给自己"
                : (snap.Done == 0 ? "先挑一件最小的事开始" : $"还剩 {snap.Total - snap.Done} 项，按自己的节奏来"));
        var accent = snap.AllDone ? Brush("#0E8F63") : Brush("#2F6BFF");
        TodoProgressArc.Stroke = accent;
        if (TxtTodoProgressPct != null) TxtTodoProgressPct.Foreground = accent;

        double from = _todoProgressShown < 0 ? 0 : GetCurrentTodoProgressFraction();
        _todoProgressTarget = snap.Fraction;
        _todoProgressShown = snap.Fraction;
        if (!animate || !IsLoaded || Math.Abs(from - snap.Fraction) < 0.002)
        {
            StopTodoProgressAnimation();
            UpdateTodoProgressArc(snap.Fraction);
            return;
        }
        _todoProgressAnimFrom = from;
        _todoProgressAnimTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _todoProgressAnimTimer.Stop();
        _todoProgressAnimTimer.Tick -= TodoProgressAnimTimer_Tick;
        _todoProgressAnimTimer.Tick += TodoProgressAnimTimer_Tick;
        _todoProgressAnimTimer.Tag = Stopwatch.StartNew();
        _todoProgressAnimTimer.Start();
    }

    private void StopTodoProgressAnimation()
    {
        if (_todoProgressAnimTimer != null) _todoProgressAnimTimer.Stop();
    }

    private double GetCurrentTodoProgressFraction()
    {
        if (_todoProgressAnimTimer == null || !_todoProgressAnimTimer.IsEnabled || _todoProgressAnimTimer.Tag is not Stopwatch sw)
            return _todoProgressShown;
        double p = Math.Clamp(sw.Elapsed.TotalMilliseconds / 460.0, 0, 1);
        double eased = 1 - Math.Pow(1 - p, 3);
        return _todoProgressAnimFrom + (_todoProgressTarget - _todoProgressAnimFrom) * eased;
    }

    private void TodoProgressAnimTimer_Tick(object? sender, EventArgs e)
    {
        if (_todoProgressAnimTimer?.Tag is not Stopwatch sw)
        {
            StopTodoProgressAnimation();
            UpdateTodoProgressArc(_todoProgressTarget);
            return;
        }
        double p = Math.Clamp(sw.Elapsed.TotalMilliseconds / 460.0, 0, 1);
        double eased = 1 - Math.Pow(1 - p, 3);
        double cur = _todoProgressAnimFrom + (_todoProgressTarget - _todoProgressAnimFrom) * eased;
        UpdateTodoProgressArc(cur);
        if (p >= 1)
        {
            StopTodoProgressAnimation();
            UpdateTodoProgressArc(_todoProgressTarget);
        }
    }

    private void UpdateTodoProgressArc(double fraction)
    {
        if (TodoProgressArc == null) return;
        fraction = Math.Clamp(fraction, 0, 1);
        if (TxtTodoProgressPct != null)
            TxtTodoProgressPct.Text = fraction <= 0.0005 ? "0%" : $"{Math.Round(fraction * 100)}%";
        if (fraction <= 0.0005)
        {
            TodoProgressArc.Data = Geometry.Empty;
            return;
        }
        const double cx = 28, cy = 28, r = 21;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            var start = new Point(cx, cy - r);
            ctx.BeginFigure(start, isFilled: false, isClosed: false);
            if (fraction >= 0.999)
            {
                var bottom = new Point(cx, cy + r);
                ctx.ArcTo(bottom, new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                ctx.ArcTo(start, new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            }
            else
            {
                double angle = -Math.PI / 2 + fraction * Math.PI * 2;
                var end = new Point(cx + r * Math.Cos(angle), cy + r * Math.Sin(angle));
                ctx.ArcTo(end, new Size(r, r), 0, fraction > 0.5, SweepDirection.Clockwise, true, false);
            }
        }
        geo.Freeze();
        TodoProgressArc.Data = geo;
    }

    /// <summary>勾选完成待办时在勾选位置撒一小簇粒子；全部清空时再落一层彩纸。</summary>
    private void PlayTodoCompletionFx(Point? origin, bool celebrateAllDone)
    {
        if (TodoFxLayer == null || PageTodo?.Visibility != Visibility.Visible) return;
        double w = TodoFxLayer.ActualWidth;
        double h = TodoFxLayer.ActualHeight;
        if (w < 20 || h < 20) return;

        Point center = origin ?? new Point(w * 0.55, h * 0.32);
        center = new Point(Math.Clamp(center.X, 18, w - 18), Math.Clamp(center.Y, 18, h - 18));

        // 中心扩散环
        var ring = new Ellipse
        {
            Width = 22,
            Height = 22,
            Stroke = Brush("#2F6BFF"),
            StrokeThickness = 2.2,
            Opacity = 0.8,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(0.5, 0.5),
        };
        Canvas.SetLeft(ring, center.X - 11);
        Canvas.SetTop(ring, center.Y - 11);
        TodoFxLayer.Children.Add(ring);
        var ringScale = (ScaleTransform)ring.RenderTransform;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ringScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.5, 2.6, TimeSpan.FromMilliseconds(560)) { EasingFunction = ease });
        ringScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.5, 2.6, TimeSpan.FromMilliseconds(560)) { EasingFunction = ease });
        var ringFade = new DoubleAnimation(0.8, 0, TimeSpan.FromMilliseconds(520)) { BeginTime = TimeSpan.FromMilliseconds(60) };
        ringFade.Completed += (_, _) => { try { TodoFxLayer.Children.Remove(ring); } catch { } };
        ring.BeginAnimation(OpacityProperty, ringFade);

        // 小粒子
        string[] colors = { "#2F6BFF", "#6B5CE7", "#18A47A", "#F0A03C", "#E0567A", "#3BA7D8" };
        int count = 12;
        for (int i = 0; i < count; i++)
        {
            double size = 4.5 + (i % 4) * 1.1;
            var dot = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = Brush(colors[i % colors.Length]),
                Opacity = 1,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(1, 1),
            };
            Canvas.SetLeft(dot, center.X - size / 2);
            Canvas.SetTop(dot, center.Y - size / 2);
            TodoFxLayer.Children.Add(dot);
            double angle = (Math.PI * 2 * i / count) + (i % 3) * 0.14 - 0.2;
            double dist = 34 + (i % 5) * 7;
            double dx = Math.Cos(angle) * dist;
            double dy = Math.Sin(angle) * dist - 10;
            var dur = TimeSpan.FromMilliseconds(460 + (i % 3) * 70);
            dot.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(center.X - size / 2, center.X - size / 2 + dx, dur) { EasingFunction = ease });
            dot.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(center.Y - size / 2, center.Y - size / 2 + dy, dur) { EasingFunction = ease });
            var sc = (ScaleTransform)dot.RenderTransform;
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.25, dur));
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.25, dur));
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300)) { BeginTime = TimeSpan.FromMilliseconds(180) };
            fade.Completed += (_, _) => { try { TodoFxLayer.Children.Remove(dot); } catch { } };
            dot.BeginAnimation(OpacityProperty, fade);
        }

        if (celebrateAllDone)
        {
            // 顶部落下的彩纸，给「今日清零」一点仪式感
            string[] paperColors = { "#2F6BFF", "#6B5CE7", "#18A47A", "#F3B33D", "#E0567A", "#45B6E8", "#FF8A65" };
            var rnd = new Random();
            for (int i = 0; i < 30; i++)
            {
                double pw = 5 + rnd.NextDouble() * 4;
                double ph = 8 + rnd.NextDouble() * 7;
                var paper = new Border
                {
                    Width = pw,
                    Height = ph,
                    CornerRadius = new CornerRadius(1.5),
                    Background = Brush(paperColors[i % paperColors.Length]),
                    Opacity = 0,
                    IsHitTestVisible = false,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new RotateTransform(rnd.Next(-30, 30)),
                };
                double startX = w * (0.12 + rnd.NextDouble() * 0.76);
                double startY = -18 - rnd.NextDouble() * 30;
                double endY = h * (0.45 + rnd.NextDouble() * 0.42);
                double driftX = rnd.Next(-45, 46);
                Canvas.SetLeft(paper, startX);
                Canvas.SetTop(paper, startY);
                TodoFxLayer.Children.Add(paper);
                var delay = TimeSpan.FromMilliseconds(rnd.Next(0, 160));
                var dur = TimeSpan.FromMilliseconds(1000 + rnd.Next(0, 420));
                var fall = new DoubleAnimation(startY, endY, dur)
                {
                    BeginTime = delay,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
                };
                fall.Completed += (_, _) => { try { TodoFxLayer.Children.Remove(paper); } catch { } };
                paper.BeginAnimation(Canvas.TopProperty, fall);
                paper.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(startX, startX + driftX, dur) { BeginTime = delay });
                var rot = (RotateTransform)paper.RenderTransform;
                double spin = (i % 2 == 0 ? 1 : -1) * (360 + rnd.Next(0, 300));
                rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(rot.Angle, rot.Angle + spin, dur) { BeginTime = delay });
                var paperFade = new DoubleAnimationUsingKeyFrames { BeginTime = delay };
                paperFade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                paperFade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(70))));
                paperFade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(dur - TimeSpan.FromMilliseconds(220))));
                paperFade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(dur)));
                paper.BeginAnimation(OpacityProperty, paperFade);
            }
        }
    }

    internal async Task<bool> CaptureInteractionsUiAsync(string outBase)
    {
        await WaitForAutoScanAsync();
        ApplyCaptureSize();
        if (NavOverview != null) NavOverview.IsChecked = true;
        ShowPage(PageOverview);
        await Task.Delay(600);
        UpdateLayout();
        CaptureRootTo(outBase);
        string dir = System.IO.Path.GetDirectoryName(outBase) ?? "";
        string stem = System.IO.Path.GetFileNameWithoutExtension(outBase);
        string ext = System.IO.Path.GetExtension(outBase);
        await RescanAsync();
        await Task.Delay(700);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-scanned" + ext));
        if (NavVerified != null) NavVerified.IsChecked = true;
        ShowPage(PageVerified);
        await Task.Delay(500);
        PageVerified.BeginAnimation(OpacityProperty, null);
        PageVerified.Opacity = 1;
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-verified" + ext));
        if (_updatableAll.Any(i => i.Status == Maxxing.Models.VerifyStatus.Uncertain))
        {
            ListVerified.ItemsSource = _updatableAll.Where(i => i.Status == Maxxing.Models.VerifyStatus.Uncertain).ToList();
            await Task.Delay(300);
            PageVerified.BeginAnimation(OpacityProperty, null);
            PageVerified.Opacity = 1;
            UpdateLayout();
            CaptureRootTo(System.IO.Path.Combine(dir, stem + "-uncertain" + ext));
            ListVerified.ItemsSource = _updatableAll;
            UpdateSelectionUi();
        }
        if (NavGreen != null) NavGreen.IsChecked = true;
        ShowPage(PageGreen);
        await Task.Delay(450);
        PageGreen.BeginAnimation(OpacityProperty, null);
        PageGreen.Opacity = 1;
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-green" + ext));
        if (BtnGreenCriteria?.ToolTip is System.Windows.Controls.ToolTip greenTip)
        {
            greenTip.IsOpen = true;
            await Task.Delay(350);
            UpdateLayout();
            try
            {
                int tw = Math.Max(1, (int)Math.Ceiling(greenTip.ActualWidth));
                int th = Math.Max(1, (int)Math.Ceiling(greenTip.ActualHeight));
                var rtbTip = new System.Windows.Media.Imaging.RenderTargetBitmap(tw, th, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                rtbTip.Render(greenTip);
                var encTip = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encTip.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtbTip));
                using (var fsTip = System.IO.File.Create(System.IO.Path.Combine(dir, stem + "-green-tip" + ext))) encTip.Save(fsTip);
            }
            catch { }
            greenTip.IsOpen = false;
        }
        if (NavFreeTier != null) NavFreeTier.IsChecked = true;
        ShowPage(PageFreeTier);
        await Task.Delay(650);
        PageFreeTier.BeginAnimation(OpacityProperty, null);
        PageFreeTier.Opacity = 1;
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-freetier" + ext));
        bool freetierOk = PageFreeTier.Visibility == Visibility.Visible
                          && FreeTierContentPanel?.Children.Count == 1
                          && _freeTierBoardRoot != null
                          && FreeTierContentPanel.Children.Contains(_freeTierBoardRoot)
                          && !UsageContentPanel.Children.Contains(_freeTierBoardRoot)
                          && IsDirectlyBelowSidebarNavItem(NavFreeTier, NavUsage);
        if (NavUsage != null) NavUsage.IsChecked = true;
        ShowPage(PageUsage);
        await Task.Delay(550);
        PageUsage.BeginAnimation(OpacityProperty, null);
        PageUsage.Opacity = 1;
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-usage" + ext));
        if (NavHistory != null) NavHistory.IsChecked = true;
        ShowPage(PageHistory);
        await Task.Delay(900);
        PageHistory.BeginAnimation(OpacityProperty, null);
        PageHistory.Opacity = 1;
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-history" + ext));
        if (NavTodo != null) NavTodo.IsChecked = true;
        ShowPage(PageTodo);
        await Task.Delay(500);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-todo" + ext));
        if (NavTimeUse != null) NavTimeUse.IsChecked = true;
        ShowPage(PageTimeUse);
        await Task.Delay(420);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-timeuse" + ext));
        if (TimeRangeWeek != null) TimeRangeWeek.IsChecked = true;
        await Task.Delay(300);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-timeuse-week" + ext));
        if (NavSettings != null) NavSettings.IsChecked = true;
        ShowPage(PageSettings);
        await Task.Delay(380);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-settings" + ext));
        // 解除占用与关于没有独立的 UI 测试入口，这里并入现有入口一起取证（不新增命令行参数）
        if (NavRelease != null) NavRelease.IsChecked = true;
        ShowPage(PageRelease);
        await Task.Delay(380);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-release" + ext));
        // 桌面布局页没有独立 UI 测试入口，并入现有入口截图取证（不新增命令行参数，不影响 ok 判定）
        if (NavLayout != null) NavLayout.IsChecked = true;
        ShowPage(PageLayout);
        RefreshLayoutPage();
        await Task.Delay(420);
        PageLayout.BeginAnimation(OpacityProperty, null);
        PageLayout.Opacity = 1;
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-layout" + ext));
        if (NavAbout != null) NavAbout.IsChecked = true;
        ShowPage(PageAbout);
        await Task.Delay(380);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-about" + ext));
        // 首次关闭询问弹窗纯离屏像素预览（不 Show 窗口到桌面，用户零感知，无透明黑边与裁切）
        try
        {
            System.Windows.Window? closeDlg = null;
            Dialogs.AppDialog.PromptCloseAction(null, "tray", w => closeDlg = w);
            if (closeDlg != null && closeDlg.Content is System.Windows.Controls.Grid dlgRoot)
            {
                closeDlg.Opacity = 1;
                double targetW = closeDlg.Width;
                dlgRoot.Margin = new Thickness(18);
                dlgRoot.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEC, 0xF2, 0xFC));
                dlgRoot.Measure(new System.Windows.Size(targetW, double.PositiveInfinity));
                double targetH = dlgRoot.DesiredSize.Height;
                dlgRoot.Arrange(new System.Windows.Rect(0, 0, targetW, targetH));
                dlgRoot.UpdateLayout();
                int pw = (int)Math.Ceiling(targetW), ph = (int)Math.Ceiling(dlgRoot.ActualHeight);
                var rtbDlg = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                rtbDlg.Render(dlgRoot);
                var encDlg = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encDlg.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtbDlg));
                using (var fsDlg = System.IO.File.Create(System.IO.Path.Combine(dir, stem + "-close-prompt" + ext))) encDlg.Save(fsDlg);
            }
        }
        catch (System.Exception exClose) { AppLog.Info("close prompt preview failed: " + exClose.Message); }
        return freetierOk;
    }

    private static bool IsDirectlyBelowSidebarNavItem(RadioButton? rb, RadioButton? anchor)
    {
        if (rb == null || anchor == null || ReferenceEquals(rb, anchor)) return false;
        if (LogicalTreeHelper.GetParent(rb) is not Panel panel || !ReferenceEquals(LogicalTreeHelper.GetParent(anchor), panel)) return false;
        int rbIdx = -1, anchorIdx = -1;
        for (int i = 0; i < panel.Children.Count; i++)
        {
            if (ReferenceEquals(panel.Children[i], rb)) rbIdx = i;
            if (ReferenceEquals(panel.Children[i], anchor)) anchorIdx = i;
        }
        return anchorIdx >= 0 && rbIdx == anchorIdx + 1;
    }
}
