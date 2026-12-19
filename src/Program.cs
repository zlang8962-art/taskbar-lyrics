using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Forms = System.Windows.Forms;
using MediaManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using MediaSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

[assembly: System.Reflection.AssemblyTitle("任务栏歌词")]
[assembly: System.Reflection.AssemblyProduct("任务栏歌词")]
[assembly: System.Reflection.AssemblyVersion("0.1.4.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.1.4.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace TaskbarLyrics
{
    sealed class Program : IDisposable
    {
        readonly Application app;
        TaskbarWindow window;
        BitmapSource artwork;
        readonly Forms.NotifyIcon tray;
        readonly System.Drawing.Icon trayIcon;
        readonly Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
        readonly Forms.ToolStripMenuItem statusItem;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        readonly Stopwatch time = Stopwatch.StartNew();
        readonly PlaybackClock clock = new PlaybackClock();
        readonly LyricService service = new LyricService();
        readonly LocalStore store;
        readonly bool preview, noNetwork;
        readonly string diagnosticPath;
        MediaManager manager;
        MediaSession session;
        Track track;
        Lyrics lyrics;
        CancellationTokenSource lookup;
        bool refreshing, closed, waitingForDuration, artworkRequested;
        bool mediaDirty = true;
        int mediaRevision;
        DateTimeOffset timelineStamp;
        double nextRefresh, nextMetadata, nextTheme, durationDeadline;
        double trackChangeGraceUntil;
        string status = "等待 Spotify 播放";
        string lastDiagnostic;

        [STAThread]
        static void Main(string[] args)
        {
            bool ownsMutex;
            using (var instance = new Mutex(true, @"Local\TaskbarLyrics.Personal", out ownsMutex))
            {
                if (!ownsMutex)
                {
                    if (!args.Contains("--startup"))
                        Notice("已有任务栏歌词在运行。请右键托盘图标选择「退出」，再启动这个版本。");
                    return;
                }
                Forms.Application.EnableVisualStyles();
                var diagnosticIndex = Array.IndexOf(args, "--diagnostic");
                var diagnostic = diagnosticIndex >= 0 && diagnosticIndex + 1 < args.Length ? args[diagnosticIndex + 1] : null;
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                using (var program = new Program(app, args.Contains("--preview"), args.Contains("--offline"), diagnostic))
                    app.Run();
            }
        }

        Program(Application app, bool preview, bool noNetwork, string diagnosticPath)
        {
            this.app = app;
            this.preview = preview;
            this.noNetwork = noNetwork;
            this.diagnosticPath = diagnosticPath;
            store = new LocalStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskbarLyrics"));
            window = new TaskbarWindow();
            statusItem = new Forms.ToolStripMenuItem(status) { Enabled = false };
            menu.Items.Add(statusItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            Add("歌词提前 / 延后…", AdjustOffset);
            Add("选择在线歌词版本…", async () => await PickLyricsAsync());
            Add("导入本地 LRC…", ImportLyrics);
            Add("调整任务栏位置…", AdjustPlacement);
            var online = Add("自动匹配在线歌词", () => {
                store.Settings.Offline = !store.Settings.Offline;
                SaveSettings();
                ReloadLyrics();
            });
            var settings = new Forms.ToolStripMenuItem("设置");
            menu.Items.Add(settings);
            var startup = new Forms.ToolStripMenuItem("开机自启动", null, (sender, args) => ToggleStartup());
            var colors = new Forms.ToolStripMenuItem("字体颜色");
            var automaticColor = new Forms.ToolStripMenuItem("跟随系统", null, (sender, args) => SetTextColor(null));
            var customColor = new Forms.ToolStripMenuItem("自定义颜色…", null, (sender, args) => PickTextColor());
            colors.DropDownItems.AddRange(new Forms.ToolStripItem[] { automaticColor, customColor });
            var display = new Forms.ToolStripMenuItem("竖向任务栏显示方案");
            AddDisplayMode(display, "贴边单行", SideMode.Edge);
            AddDisplayMode(display, "栏内分词", SideMode.Inside);
            AddDisplayMode(display, "封面悬停展开", SideMode.Hover);
            settings.DropDownItems.AddRange(new Forms.ToolStripItem[] { display, startup, colors });
            settings.DropDownOpening += delegate {
                startup.Checked = LoginStartup.IsEnabled();
                automaticColor.Checked = !store.Settings.TextColor.HasValue;
                customColor.Checked = store.Settings.TextColor.HasValue;
            };
            menu.Opening += delegate {
                online.Checked = !Offline;
                statusItem.Text = track != null && !clock.Ready ? track.Title + " · 等待 Spotify 提供播放进度" : status;
            };
            menu.Items.Add(new Forms.ToolStripSeparator());
            Add("退出", () => app.Shutdown());
            trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath);
            tray = new Forms.NotifyIcon {
                Icon = trayIcon ?? System.Drawing.SystemIcons.Application,
                Text = "任务栏歌词 " + typeof(Program).Assembly.GetName().Version.ToString(3),
                ContextMenuStrip = menu, Visible = true
            };
            timer.Tick += Tick;
            timer.Start();
        }

        bool Offline { get { return noNetwork || store.Settings.Offline; } }

        void AddDisplayMode(Forms.ToolStripMenuItem parent, string caption, SideMode mode)
        {
            var item = new Forms.ToolStripMenuItem(caption);
            parent.DropDownOpening += delegate { item.Checked = store.Settings.SideDisplay == mode; };
            item.Click += delegate {
                if (store.Settings.SideDisplay == mode) return;
                store.Settings.SideDisplay = mode;
                SaveSettings();
            };
            parent.DropDownItems.Add(item);
        }

        void ToggleStartup()
        {
            try { LoginStartup.SetEnabled(!LoginStartup.IsEnabled(), Forms.Application.ExecutablePath); }
            catch (IOException) { Notice("无法更改开机自启动设置。"); }
            catch (UnauthorizedAccessException) { Notice("无法更改开机自启动设置。"); }
            catch (System.Security.SecurityException) { Notice("无法更改开机自启动设置。"); }
        }

        void PickTextColor()
        {
            using (var picker = new Forms.ColorDialog { FullOpen = true })
            {
                if (store.Settings.TextColor.HasValue)
                    picker.Color = System.Drawing.Color.FromArgb(unchecked((int)0xFF000000) | store.Settings.TextColor.Value);
                if (picker.ShowDialog() == Forms.DialogResult.OK)
                    SetTextColor(picker.Color.ToArgb() & 0xFFFFFF);
            }
        }

        void SetTextColor(int? color)
        {
            store.Settings.TextColor = color;
            window.RefreshTheme(color);
            SaveSettings();
        }

        Forms.ToolStripMenuItem Add(string caption, Action click)
        {
            var item = new Forms.ToolStripMenuItem(caption);
            item.Click += delegate { click(); };
            menu.Items.Add(item);
            return item;
        }

        async void Tick(object sender, EventArgs args)
        {
            if (closed) return;
            double now = time.Elapsed.TotalSeconds;
            if (diagnosticPath != null && now > 16) { app.Shutdown(); return; }
            RestoreTaskbarWindow();
            if (now >= nextTheme)
            {
                nextTheme = now + 3;
                window.RefreshTheme(store.Settings.TextColor);
            }
            if (preview)
            {
                var line = ((int)now / 7) % 2 == 0 ? "任务栏歌词预览 · 这一行放不下时会向左滚动，直到露出句尾" : "当前歌词会随进度切换";
                window.Render(line, "下一句歌词", store.Settings);
                ReportDiagnostic("preview visible=" + window.IsVisible);
                return;
            }
            if (!refreshing && now >= nextRefresh)
            {
                refreshing = true;
                nextRefresh = now + 0.25;
                try { await RefreshAsync(); }
                catch (Exception error)
                {
                    if (closed) return;
                    SetStatus("无法读取 Spotify 播放进度");
                    ReportDiagnostic("media error: " + error.GetType().Name + " 0x" + error.HResult.ToString("X8"));
                    Detach();
                    manager = null;
                    clock.Reset(DateTimeOffset.MinValue);
                    nextRefresh = now + 2;
                }
                finally { refreshing = false; }
            }
            if (closed) return;
            if (waitingForDuration && track != null && (track.Duration > 0 || now >= durationDeadline))
            {
                waitingForDuration = false;
                StartLookup(track);
            }
            RenderCurrent(time.Elapsed.TotalSeconds);
        }

        void RenderCurrent(double now)
        {
            RestoreTaskbarWindow();
            var displayed = mediaDirty || now < trackChangeGraceUntil ? null : track;
            var offset = (store.Settings.PlayerOffset + store.TrackOffset(displayed)) / 1000.0;
            string upcoming = "";
            var text = displayed != null && lyrics != null && clock.Ready
                ? lyrics.At(clock.Position + offset, out upcoming, bridgeShortGaps: true) : "";
            if (String.IsNullOrEmpty(text))
            {
                text = displayed == null ? "任务栏歌词" : displayed.Title;
                upcoming = displayed == null ? (track == null ? "等待 Spotify 播放" : "正在切换歌曲") : displayed.Artist;
            }
            window.Render(text, upcoming, store.Settings, displayed != null);
        }

        void RestoreTaskbarWindow()
        {
            if (window.HasNativeWindow) return;
            // Explorer can destroy its owned windows when it rebuilds the taskbar.
            window.StopTrackingForeground();
            window = new TaskbarWindow();
            window.SetArtwork(artwork);
            window.RefreshTheme(store.Settings.TextColor);
        }

        async Task RefreshAsync()
        {
            if (manager == null) manager = await MediaManager.RequestAsync();
            if (closed) return;
            if (session == null || time.Elapsed.TotalSeconds >= nextMetadata)
            {
                var current = manager.GetSessions()
                    .Where(item => item.SourceAppUserModelId.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderByDescending(item => item.GetPlaybackInfo().PlaybackStatus == PlaybackStatus.Playing)
                    .FirstOrDefault();
                if (!Object.ReferenceEquals(current, session))
                {
                    Detach();
                    SwitchTrack(null, DateTimeOffset.MinValue);
                    session = current;
                    if (session != null) session.MediaPropertiesChanged += OnMediaChanged;
                    mediaDirty = true;
                }
            }
            if (session == null)
            {
                SetStatus("等待 Spotify 桌面端播放");
                ReportDiagnostic("no Spotify media session");
                nextMetadata = time.Elapsed.TotalSeconds + 1;
                return;
            }

            if (mediaDirty || time.Elapsed.TotalSeconds >= nextMetadata)
            {
                var revision = mediaRevision;
                var metadata = await session.TryGetMediaPropertiesAsync();
                if (closed || revision != mediaRevision) return;
                mediaDirty = false;
                var now = time.Elapsed.TotalSeconds;
                nextMetadata = now + (now < trackChangeGraceUntil ? 0.25 : 1);
                var current = metadata == null || String.IsNullOrWhiteSpace(metadata.Title)
                    ? null : new Track(metadata.Title, metadata.Artist, metadata.AlbumTitle);
                if ((track == null ? null : track.Key) != (current == null ? null : current.Key))
                    SwitchTrack(current, timelineStamp);
                if (track != null && !artworkRequested && metadata.Thumbnail != null)
                {
                    artworkRequested = true;
                    LoadArtwork(track, metadata.Thumbnail);
                }
            }
            if (track == null || mediaDirty) return;
            var timeline = session.GetTimelineProperties();
            var playback = session.GetPlaybackInfo();
            var playing = playback.PlaybackStatus == PlaybackStatus.Playing;
            var length = (timeline.EndTime - timeline.StartTime).TotalSeconds;
            var position = (timeline.Position - timeline.StartTime).TotalSeconds;
            var rate = playback.PlaybackRate.GetValueOrDefault(1);
            if (rate <= 0 || Double.IsNaN(rate)) rate = 1;
            if (!clock.Ready && timeline.LastUpdatedTime == timelineStamp && position >= 0 && position < 3 &&
                (DateTimeOffset.UtcNow - timelineStamp).TotalSeconds < 2)
                clock.Reset(DateTimeOffset.MinValue);
            var previousPosition = clock.Ready ? clock.Position : 0;
            clock.Update(timeline.LastUpdatedTime, position, length, playing, rate);
            // Spotify can reset the position before publishing the new song metadata.
            if (clock.Ready && position < 3 && previousPosition - clock.Position > 4)
            {
                trackChangeGraceUntil = time.Elapsed.TotalSeconds + 1.5;
                nextMetadata = 0;
            }
            if (clock.Ready && length > 0 && length < 86400) track.Duration = length;
            if (timeline.LastUpdatedTime > timelineStamp) timelineStamp = timeline.LastUpdatedTime;
            ReportDiagnostic("Spotify session; duration=" + track.Duration.ToString("0", CultureInfo.InvariantCulture) +
                "; clock=" + clock.Ready + "; playing=" + playing);
        }

        void OnMediaChanged(MediaSession source, MediaPropertiesChangedEventArgs args)
        {
            app.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => {
                if (closed || !Object.ReferenceEquals(source, session)) return;
                mediaRevision++;
                mediaDirty = true;
                RenderCurrent(time.Elapsed.TotalSeconds);
            }));
        }

        void Detach()
        {
            if (session != null) session.MediaPropertiesChanged -= OnMediaChanged;
            session = null;
            mediaDirty = true;
            timelineStamp = DateTimeOffset.MinValue;
        }

        void SwitchTrack(Track current, DateTimeOffset previousStamp)
        {
            CancelLookup();
            clock.Reset(previousStamp);
            trackChangeGraceUntil = 0;
            track = current;
            lyrics = null;
            artworkRequested = false;
            artwork = null;
            window.SetArtwork(null);
            ReloadLyrics();
        }

        async void LoadArtwork(Track target, IRandomAccessStreamReference reference)
        {
            try
            {
                using (var thumbnail = await reference.OpenReadAsync())
                using (var stream = thumbnail.AsStreamForRead())
                {
                    if (closed || !ReferenceEquals(track, target)) return;
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth = 96;
                    image.StreamSource = stream;
                    image.EndInit();
                    artwork = image;
                    window.SetArtwork(image);
                }
            }
            catch (Exception error)
            {
                if (!closed && ReferenceEquals(track, target))
                    ReportDiagnostic("artwork unavailable: " + error.GetType().Name);
            }
        }

        void ReloadLyrics()
        {
            CancelLookup();
            waitingForDuration = false;
            if (track == null) { SetStatus("等待 Spotify 播放"); return; }
            lyrics = store.ReadLyrics(track);
            if (lyrics != null) SetStatus(track.Title + " · 已载入本地歌词");
            else if (Offline) SetStatus(track.Title + " · 在线歌词已关闭，可导入本地 LRC");
            else
            {
                waitingForDuration = true;
                durationDeadline = time.Elapsed.TotalSeconds + 0.8;
                SetStatus(track.Title + " · 正在匹配歌词");
            }
        }

        async void StartLookup(Track target)
        {
            var request = BeginLookup();
            try
            {
                var result = await service.FindAsync(target, request.Token);
                if (!CurrentRequest(request, target)) return;
                if (result != null) UseLyrics(target, result.syncedLyrics);
                else SetStatus(target.Title + " · 可手选歌词版本或导入 LRC");
            }
            catch (Exception)
            {
                if (CurrentRequest(request, target)) SetStatus(target.Title + " · 在线歌词查询失败");
            }
            finally { FinishLookup(request); }
        }

        async Task PickLyricsAsync()
        {
            var target = track;
            if (target == null || Offline) { Notice("请播放 Spotify，并开启自动匹配在线歌词。"); return; }
            waitingForDuration = false;
            var request = BeginLookup();
            try
            {
                SetStatus(target.Title + " · 正在搜索歌词版本");
                var results = await service.SearchAsync(target, request.Token);
                if (!CurrentRequest(request, target)) return;
                if (results.Length == 0) { Notice("没有找到带时间轴的歌词，可导入本地 LRC。"); return; }
                using (var dialog = new Forms.Form { Text = "选择歌词版本", Width = 620, Height = 300,
                    StartPosition = Forms.FormStartPosition.CenterScreen })
                using (var list = new Forms.ListBox { Dock = Forms.DockStyle.Fill, HorizontalScrollbar = true })
                {
                    list.Items.AddRange(results.Select(result => (object)result.Label).ToArray());
                    list.SelectedIndex = 0;
                    list.DoubleClick += delegate { dialog.DialogResult = Forms.DialogResult.OK; };
                    dialog.Controls.Add(list);
                    AddDialogButtons(dialog);
                    if (dialog.ShowDialog() == Forms.DialogResult.OK && ReferenceEquals(track, target))
                        UseLyrics(target, results[list.SelectedIndex].syncedLyrics);
                }
            }
            catch (Exception)
            {
                if (CurrentRequest(request, target)) Notice("在线查询失败，请稍后重试。");
            }
            finally
            {
                if (CurrentRequest(request, target)) SetStatus(target.Title + (lyrics == null ? " · 未载入歌词" : " · 已载入歌词"));
                FinishLookup(request);
            }
        }

        CancellationTokenSource BeginLookup()
        {
            CancelLookup();
            return lookup = new CancellationTokenSource();
        }

        bool CurrentRequest(CancellationTokenSource request, Track target)
        {
            return !closed && ReferenceEquals(lookup, request) && ReferenceEquals(track, target);
        }

        void CancelLookup()
        {
            if (lookup == null) return;
            var request = lookup;
            lookup = null;
            request.Cancel();
        }

        void FinishLookup(CancellationTokenSource request)
        {
            if (ReferenceEquals(request, lookup)) lookup = null;
            request.Dispose();
        }

        void UseLyrics(Track target, string raw)
        {
            var parsed = Lyrics.Parse(raw);
            if (parsed == null) { SetStatus("没有检测到有效的 LRC 时间戳"); return; }
            lyrics = parsed;
            try { store.SaveLyrics(target, raw); }
            catch (IOException) { SetStatus("歌词已载入，本地保存失败"); return; }
            catch (UnauthorizedAccessException) { SetStatus("歌词已载入，本地保存失败"); return; }
            SetStatus(target.Title + " · 已载入歌词");
        }

        void ImportLyrics()
        {
            var target = track;
            if (target == null) { Notice("先播放要导入歌词的歌曲。"); return; }
            using (var picker = new Forms.OpenFileDialog { Title = "为 " + target.Title + " 导入歌词",
                Filter = "LRC 歌词 (*.lrc)|*.lrc|所有文件 (*.*)|*.*" })
            {
                if (picker.ShowDialog() != Forms.DialogResult.OK || !ReferenceEquals(track, target)) return;
                try
                {
                    var raw = File.ReadAllText(picker.FileName);
                    if (Lyrics.Parse(raw) == null) { Notice("文件里没有有效的 LRC 时间戳。"); return; }
                    waitingForDuration = false;
                    CancelLookup();
                    UseLyrics(target, raw);
                }
                catch (IOException) { Notice("读取歌词文件失败。"); }
                catch (UnauthorizedAccessException) { Notice("无法访问歌词文件。"); }
            }
        }

        void AdjustOffset()
        {
            var target = track;
            using (var dialog = MakeDialog("歌词提前 / 延后"))
            {
                var controls = MakeControls(dialog);
                var global = Number(controls, "Spotify 整体（秒）", store.Settings.PlayerOffset / 1000m, -30, 30, 0.1m, 1);
                var song = Number(controls, "当前歌曲（秒）", store.TrackOffset(target) / 1000m, -30, 30, 0.1m, 1);
                song.Enabled = target != null;
                controls.Controls.Add(new Forms.Label { Text = "正数提前，负数延后。两项会相加。", AutoSize = true });
                AddDialogButtons(dialog);
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                store.Settings.PlayerOffset = (int)(global.Value * 1000m);
                if (target != null)
                {
                    if (song.Value == 0) store.Settings.TrackOffsets.Remove(target.Key);
                    else store.Settings.TrackOffsets[target.Key] = (int)(song.Value * 1000m);
                }
                SaveSettings();
            }
        }

        void AdjustPlacement()
        {
            bool vertical = window.IsVertical;
            var settings = store.Settings;
            using (var dialog = MakeDialog(vertical ? "竖向任务栏歌词位置" : "任务栏歌词位置"))
            {
                var controls = MakeControls(dialog);
                var automatic = new Forms.CheckBox { Text = "自动避开任务栏按钮", Checked = settings.AutoVertical, AutoSize = true };
                if (vertical)
                {
                    dialog.Height += 45;
                    controls.Controls.Add(automatic);
                }
                var start = new Forms.CheckBox { Text = vertical ? "从顶部定位（取消则从底部）" : "从任务栏左边定位",
                    Checked = vertical ? settings.FromTop : settings.Left, AutoSize = true };
                controls.Controls.Add(start);
                var inset = Number(controls, "距离所选边缘", vertical ? settings.VerticalInset : settings.Inset,
                    0, vertical ? 4000 : 800, 10, 0);
                var length = Number(controls, vertical ? "最大显示高度" : "显示宽度",
                    vertical ? settings.VerticalHeight : settings.Width, vertical ? 60 : 140, 650, 10, 0);
                if (vertical)
                {
                    start.Enabled = inset.Enabled = !automatic.Checked;
                    automatic.CheckedChanged += delegate { start.Enabled = inset.Enabled = !automatic.Checked; };
                }
                AddDialogButtons(dialog);
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                if (vertical)
                {
                    settings.AutoVertical = automatic.Checked;
                    settings.FromTop = start.Checked;
                    settings.VerticalInset = (int)inset.Value;
                    settings.VerticalHeight = (int)length.Value;
                }
                else
                {
                    settings.Left = start.Checked;
                    settings.Inset = (int)inset.Value;
                    settings.Width = (int)length.Value;
                }
                SaveSettings();
            }
        }

        static Forms.Form MakeDialog(string title)
        {
            return new Forms.Form { Text = title, FormBorderStyle = Forms.FormBorderStyle.FixedDialog,
                Width = 350, Height = 250, MinimizeBox = false, MaximizeBox = false,
                StartPosition = Forms.FormStartPosition.CenterScreen };
        }

        static Forms.FlowLayoutPanel MakeControls(Forms.Form dialog)
        {
            var controls = new Forms.FlowLayoutPanel { Dock = Forms.DockStyle.Fill, Padding = new Forms.Padding(12),
                FlowDirection = Forms.FlowDirection.TopDown, WrapContents = false };
            dialog.Controls.Add(controls);
            return controls;
        }

        static Forms.NumericUpDown Number(Forms.Control parent, string label, decimal value,
            decimal minimum, decimal maximum, decimal step, int decimals)
        {
            parent.Controls.Add(new Forms.Label { Text = label, AutoSize = true });
            var input = new Forms.NumericUpDown { Minimum = minimum, Maximum = maximum,
                Value = value, DecimalPlaces = decimals, Increment = step };
            parent.Controls.Add(input);
            return input;
        }

        static void AddDialogButtons(Forms.Form dialog)
        {
            var buttons = new Forms.FlowLayoutPanel { Dock = Forms.DockStyle.Bottom, Height = 38,
                FlowDirection = Forms.FlowDirection.RightToLeft, Padding = new Forms.Padding(4) };
            var cancel = new Forms.Button { Text = "取消", DialogResult = Forms.DialogResult.Cancel };
            var save = new Forms.Button { Text = "确定", DialogResult = Forms.DialogResult.OK };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(save);
            dialog.Controls.Add(buttons);
            buttons.BringToFront();
            dialog.AcceptButton = save;
            dialog.CancelButton = cancel;
        }

        void SaveSettings()
        {
            try { store.Save(); }
            catch (IOException) { Notice("无法保存设置。"); }
            catch (UnauthorizedAccessException) { Notice("无法保存设置。"); }
        }

        void SetStatus(string value) { status = value; }
        static void Notice(string value) { Forms.MessageBox.Show(value, "任务栏歌词"); }

        void ReportDiagnostic(string value)
        {
            if (diagnosticPath == null || lastDiagnostic == value) return;
            lastDiagnostic = value;
            try { File.AppendAllText(diagnosticPath, value + Environment.NewLine); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void Dispose()
        {
            closed = true;
            timer.Stop();
            window.StopTrackingForeground();
            CancelLookup();
            Detach();
            tray.Visible = false;
            tray.Dispose();
            if (trayIcon != null) trayIcon.Dispose();
            menu.Dispose();
            service.Dispose();
        }
    }
}
