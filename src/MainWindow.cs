using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Padline
{
    partial class MainWindow : Window
    {
        class Tile { public Button Button; public Border Bar; public Grid Track; }

        const string All = "*all", Favorites = "*favorites";
        const string CableSite = "https://vb-audio.com/Cable/";

        readonly Settings settings;
        readonly Engine engine;
        readonly FrameworkElement root;
        readonly Dictionary<string, Tile> tiles = new Dictionary<string, Tile>();
        readonly Dictionary<int, Action> hotkeys = new Dictionary<int, Action>();
        readonly DispatcherTimer progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        readonly DispatcherTimer errorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        readonly DispatcherTimer saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        string section = All;
        bool quitting, installing;
        Action<Key, int> captureKey; // set while the hotkey dialog is open
        IInputElement focusBeforeOverlay;
        Action overlayClosed; // clean-up of the open dialog

        readonly StackPanel sections, overlayBody, empty;
        readonly WrapPanel tilePanel;
        readonly TextBox search;
        readonly Button addButton, settingsButton, noticeButton, stopButton, voiceButton;
        readonly TextBlock noticeText, emptyTitle, emptyText, errorText, sendLabel, earsLabel;
        readonly Slider sendSlider, earsSlider;
        readonly Border overlay, dialog, errorPill;

        T Get<T>(string name) where T : class { return (T)root.FindName(name); }
        Brush Paint(string key) { return (Brush)FindResource(key); }

        public MainWindow(Settings settings)
        {
            this.settings = settings;
            engine = new Engine(settings);
            L.Language = settings.Language;

            Title = "Padline";
            Width = 1090; Height = 700; MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 14;
            Theme.Apply(Application.Current.Resources, settings.Theme, settings.Accent);
            SetResourceReference(ForegroundProperty, "Ink");
            SetResourceReference(BackgroundProperty, "Base");
            UseLayoutRounding = true;
            AllowDrop = true;
            Typography.SetNumeralAlignment(this, FontNumeralAlignment.Tabular);

            root = (FrameworkElement)Program.LoadXaml("MainWindow.xaml");
            Content = root;
            sections = Get<StackPanel>("Sections"); tilePanel = Get<WrapPanel>("Tiles");
            overlay = Get<Border>("Overlay"); dialog = Get<Border>("Dialog"); overlayBody = Get<StackPanel>("OverlayBody");
            empty = Get<StackPanel>("Empty"); emptyTitle = Get<TextBlock>("EmptyTitle"); emptyText = Get<TextBlock>("EmptyText");
            errorPill = Get<Border>("ErrorPill"); errorText = Get<TextBlock>("ErrorText");
            search = Get<TextBox>("Search"); addButton = Get<Button>("AddButton"); settingsButton = Get<Button>("SettingsButton");
            noticeText = Get<TextBlock>("NoticeText"); noticeButton = Get<Button>("NoticeButton");
            stopButton = Get<Button>("StopButton"); voiceButton = Get<Button>("VoiceButton");
            sendLabel = Get<TextBlock>("SendLabel"); sendSlider = Get<Slider>("SendSlider");
            earsLabel = Get<TextBlock>("EarsLabel"); earsSlider = Get<Slider>("EarsSlider");

            sendSlider.Value = settings.SendVolume;
            earsSlider.Value = settings.MonitorVolume;
            sendSlider.ValueChanged += (s, e) => { settings.SendVolume = e.NewValue; engine.ApplyVolumes(); SaveSoon(); };
            earsSlider.ValueChanged += (s, e) => { settings.MonitorVolume = e.NewValue; engine.ApplyVolumes(); SaveSoon(); };
            addButton.Click += (s, e) => BrowseFiles();
            settingsButton.Click += (s, e) => ShowSettings();
            noticeButton.Click += (s, e) => ShowSettings();
            stopButton.Click += (s, e) => engine.Stop(null);
            voiceButton.Click += (s, e) => { settings.MicOn = !settings.MicOn; engine.UpdateMic(); SaveSoon(); UpdateBar(); };
            search.TextChanged += (s, e) => RefreshTiles();
            Drop += OnDrop;
            PreviewKeyDown += OnPreviewKey;
            progressTimer.Tick += (s, e) => UpdateProgress();
            errorTimer.Tick += (s, e) => { errorTimer.Stop(); errorPill.Visibility = Visibility.Collapsed; };
            saveTimer.Tick += (s, e) => { saveTimer.Stop(); Save(); };
            engine.Failed += (sound, message) => Dispatcher.BeginInvoke(new Action(() => ShowError(sound.Name + ": " + message)));

            Icon = BitmapFrame.Create(Program.Resource("padline.ico"));
            SystemEvents.UserPreferenceChanged += OnSystemTheme;
            tray.Icon = Program.AppIcon;
            tray.Text = "Padline";
            tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) Reveal(); };
            tray.Visible = true;

            ApplyScale();
            ApplyTexts();
            SourceInitialized += (s, e) =>
            {
                var handle = new WindowInteropHelper(this).Handle;
                PaintTitleBar();
                HwndSource.FromHwnd(handle).AddHook(OnMessage);
                RegisterHotkeys();
            };
            RestartAudio();
            progressTimer.Start();
        }

        // ---------- lifetime ----------

        public void Reveal()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        void Quit() { quitting = true; Close(); }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (settings.CloseToTray && !quitting) { e.Cancel = true; Hide(); return; }
            Save();
            SystemEvents.UserPreferenceChanged -= OnSystemTheme;
            tray.Visible = false;
            tray.Dispose();
            engine.Dispose();
            base.OnClosing(e);
        }

        void SaveSoon() { saveTimer.Stop(); saveTimer.Start(); }
        void Save()
        {
            try { settings.Save(); }
            catch (IOException e) { ShowError(e.Message); }
            catch (UnauthorizedAccessException e) { ShowError(e.Message); }
        }

        void RestartAudio()
        {
            try { engine.Restart(); }
            catch (Exception e) { ShowError(e.Message); }
            UpdateBar();
        }

        void ShowError(string message)
        {
            errorText.Text = message;
            errorPill.Visibility = Visibility.Visible;
            errorTimer.Stop();
            errorTimer.Start();
        }

        // ---------- texts and lists ----------

        void ApplyTexts()
        {
            search.Tag = L.T("search") + "  (Ctrl+F)";
            AutomationProperties.SetName(search, L.T("search"));
            addButton.Content = L.T("add");
            settingsButton.Content = new TextBlock { Text = L.T("settings") };
            noticeButton.Content = L.T(engine.EffectName != null ? "change" : "connectMic");
            stopButton.Content = L.T("stopAll");
            sendLabel.Text = L.T("toMic"); AutomationProperties.SetName(sendSlider, L.T("toMic"));
            earsLabel.Text = L.T("toEars"); AutomationProperties.SetName(earsSlider, L.T("toEars"));
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add(L.T("show"), null, (s, e) => Reveal());
            menu.Items.Add(L.T("stopAll"), null, (s, e) => engine.Stop(null));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(L.T("exit"), null, (s, e) => Quit());
            tray.ContextMenuStrip = menu;
            UpdateBar();
            RefreshAll();
        }

        void OnSystemTheme(object sender, UserPreferenceChangedEventArgs e)
        {
            if (settings.Theme == "system" && e.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke(new Action(ApplyTheme));
        }

        void ApplyTheme()
        {
            Theme.Apply(Application.Current.Resources, settings.Theme, settings.Accent);
            PaintTitleBar();
            UpdateBar();
            RefreshAll();
        }

        void PaintTitleBar()
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            var c = ((SolidColorBrush)Paint("Side")).Color;
            int dark = Theme.IsLight(settings.Theme) ? 0 : 1, caption = c.R | c.G << 8 | c.B << 16;
            Native.DwmSetWindowAttribute(handle, 20, ref dark, 4);
            Native.DwmSetWindowAttribute(handle, 35, ref caption, 4);
        }

        // Rebuilds the open settings after a language or theme change and returns to the same field.
        void ReopenSettings(string label)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ShowSettings(label)));
        }

        void ApplyScale()
        {
            root.LayoutTransform = new ScaleTransform(settings.Scale, settings.Scale);
            MinWidth = Math.Min(860 * settings.Scale, SystemParameters.WorkArea.Width); // keeps the bottom bar visible
        }

        void UpdateBar()
        {
            bool cable = engine.CableDevice != null;
            bool effect = engine.EffectName != null;
            noticeText.Text = effect ? L.T("effectReady") + engine.EffectName : L.T(cable ? "cableReady" : "noCable");
            noticeButton.Content = L.T(effect ? "change" : "connectMic");
            noticeButton.Visibility = cable ? Visibility.Collapsed : Visibility.Visible;
            sendSlider.IsEnabled = cable || effect; sendSlider.Opacity = cable || effect ? 1 : 0.4;
            voiceButton.Visibility = effect ? Visibility.Collapsed : Visibility.Visible; // the voice is not routed through Padline
            voiceButton.IsEnabled = cable; voiceButton.Opacity = cable ? 1 : 0.5;
            voiceButton.Content = !cable ? L.T("voice") : L.T(settings.MicOn ? "voiceOn" : "voiceOff");
            voiceButton.Foreground = cable && settings.MicOn ? Paint("Accent") : Paint("Ink");
        }

        void RefreshAll() { RefreshSections(); RefreshTiles(); }

        void RefreshSections()
        {
            sections.Children.Clear();
            AddSection(All, L.T("all"), settings.Sounds.Count);
            AddSection(Favorites, L.T("favorites"), settings.Sounds.Count(s => s.Favorite));
            sections.Children.Add(new TextBlock { Text = L.T("categories"), Foreground = Paint("Muted"), FontSize = 12.5, Margin = new Thickness(13, 20, 0, 6) });
            foreach (var c in settings.Categories)
            {
                string name = c;
                var row = AddSection(name, name, settings.Sounds.Count(s => s.Category == name));
                var menu = new ContextMenu();
                menu.Items.Add(Item(L.T("rename"), () => RenameCategory(name)));
                menu.Items.Add(Item(L.T("deleteCategory"), () => DeleteCategory(name), true));
                row.ContextMenu = menu;
            }
            var add = new Button { Style = (Style)FindResource("Row"), Content = new TextBlock { Text = "+  " + L.T("newCategory"), Foreground = Paint("Muted") } };
            add.Click += (s, e) => Ask(L.T("newCategory"), L.T("categoryName"), "", name =>
            {
                if (!settings.Categories.Contains(name)) settings.Categories.Add(name);
                section = name; Changed();
                return null;
            });
            sections.Children.Add(add);
        }

        Button AddSection(string id, string label, int count)
        {
            var row = new DockPanel();
            var number = new TextBlock { Text = count.ToString(), Foreground = Paint("Muted"), Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(number, Dock.Right);
            row.Children.Add(number);
            row.Children.Add(new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis });
            var b = new Button { Style = (Style)FindResource("Row"), Content = row };
            if (section == id) { b.Background = Paint("Hover"); b.FontWeight = FontWeights.SemiBold; }
            AutomationProperties.SetName(b, label + ", " + count);
            b.Click += (s, e) =>
            {
                section = id; RefreshAll();
                var same = sections.Children.OfType<Button>().FirstOrDefault(x => AutomationProperties.GetName(x) == label + ", " + count);
                if (same != null) same.Focus();
            };
            sections.Children.Add(b);
            return b;
        }

        void RefreshTiles()
        {
            string query = search.Text.Trim();
            var shown = settings.Sounds.Where(s =>
                (section == All || (section == Favorites ? s.Favorite : s.Category == section))
                && s.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            tiles.Clear();
            tilePanel.Children.Clear();
            foreach (var s in shown) tilePanel.Children.Add(MakeTile(s));
            empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            bool none = settings.Sounds.Count == 0;
            emptyTitle.Text = L.T(none ? "empty" : "nothing");
            emptyText.Text = L.T(none ? "emptyHint" : "nothingHint");
        }

        Button MakeTile(Sound sound)
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = sound.Name, TextWrapping = TextWrapping.Wrap, MaxHeight = 40, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 26, 0) });
            var more = new Button { Content = "⋯", FontSize = 18, Width = 30, MinHeight = 26, Height = 26, Padding = new Thickness(0), Margin = new Thickness(0, -5, -7, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsTabStop = false, ToolTip = L.T("actions") };
            AutomationProperties.SetName(more, L.T("actions") + ": " + sound.Name);
            grid.Children.Add(more);
            var info = new DockPanel();
            var time = new TextBlock { Text = (sound.Favorite ? "★  " : "") + Time(sound.Length), Foreground = Paint("Muted"), FontSize = 12.5 };
            var key = new TextBlock { Text = sound.Hotkey == null ? "" : sound.Hotkey.ToString(), Foreground = Paint("Accent"), FontSize = 12.5 };
            DockPanel.SetDock(key, Dock.Right);
            info.Children.Add(key);
            info.Children.Add(time);
            Grid.SetRow(info, 1);
            grid.Children.Add(info);
            var bar = new Border { Background = Paint("Accent"), CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left };
            var track = new Grid { Height = 3, Margin = new Thickness(0, 5, 0, 0) };
            track.Children.Add(bar);
            Grid.SetRow(track, 2);
            grid.Children.Add(track);

            var b = new Button { Style = (Style)FindResource("Tile"), Content = grid, ToolTip = sound.Name };
            AutomationProperties.SetName(b, sound.Name + (sound.Hotkey == null ? "" : ", " + sound.Hotkey));
            b.Click += (s, e) => Toggle(sound);
            b.ContextMenu = new ContextMenu();
            b.ContextMenuOpening += (s, e) => FillMenu(b.ContextMenu, sound);
            b.KeyDown += (s, e) => { if (e.Key == Key.F2) { e.Handled = true; AskRename(sound); } };
            more.Click += (s, e) => { e.Handled = true; FillMenu(b.ContextMenu, sound); b.ContextMenu.PlacementTarget = more; b.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; b.ContextMenu.IsOpen = true; };
            b.ContextMenu.Closed += (s, e) => { b.ContextMenu.PlacementTarget = b; b.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint; };
            tiles[sound.Id] = new Tile { Button = b, Bar = bar, Track = track };
            return b;
        }

        static string Time(double seconds)
        {
            if (seconds <= 0) return "";
            if (seconds < 10) return seconds.ToString("0.0") + (L.Language == "en" ? " s" : " с");
            return ((int)seconds / 60) + ":" + ((int)seconds % 60).ToString("00");
        }

        void FillMenu(ContextMenu menu, Sound sound)
        {
            menu.Items.Clear();
            menu.Items.Add(Item(L.T(engine.Progress().ContainsKey(sound.Id) ? "stop" : "play"), () => Toggle(sound)));
            menu.Items.Add(Item(L.T(sound.Favorite ? "unfavorite" : "favorite"), () => { sound.Favorite = !sound.Favorite; Changed(); }));
            menu.Items.Add(Item(L.T("hotkey"), () => AskHotkey(sound.Name, sound.Hotkey, k => { sound.Hotkey = k; Changed(); })));
            menu.Items.Add(Item(L.T("volume"), () => AskVolume(sound)));
            menu.Items.Add(Item(L.T("trim"), () => AskTrim(sound)));
            var category = new MenuItem { Header = L.T("category") };
            foreach (var c in new string[] { null }.Concat(settings.Categories))
            {
                string name = c;
                var item = Item(name ?? L.T("noCategory"), () => { sound.Category = name; Changed(); });
                item.IsChecked = sound.Category == name;
                category.Items.Add(item);
            }
            menu.Items.Add(category);
            menu.Items.Add(Item(L.T("rename"), () => AskRename(sound)));
            menu.Items.Add(Item(L.T("remove"), () =>
            {
                engine.Stop(sound.Id);
                settings.Sounds.Remove(sound);
                RegisterHotkeys();
                Changed();
            }, true));
        }

        MenuItem Item(string text, Action action, bool danger = false)
        {
            var item = new MenuItem { Header = new TextBlock { Text = text } };
            AutomationProperties.SetName(item, text);
            if (danger) item.Foreground = Paint("Danger");
            item.Click += (s, e) => { e.Handled = true; action(); };
            return item;
        }

        void Changed() { SaveSoon(); RefreshAll(); }

        void RenameCategory(string old)
        {
            Ask(L.T("rename"), L.T("categoryName"), old, name =>
            {
                if (name != old && settings.Categories.Contains(name)) settings.Categories.Remove(old);
                else settings.Categories[settings.Categories.IndexOf(old)] = name;
                foreach (var s in settings.Sounds) if (s.Category == old) s.Category = name;
                if (section == old) section = name;
                Changed();
                return null;
            });
        }

        void DeleteCategory(string name)
        {
            settings.Categories.Remove(name);
            foreach (var s in settings.Sounds) if (s.Category == name) s.Category = null;
            if (section == name) section = All;
            Changed();
        }

        // ---------- playing ----------

        void Toggle(Sound sound)
        {
            if (engine.Progress().ContainsKey(sound.Id)) engine.Stop(sound.Id);
            else if (!engine.Play(sound)) ShowError(L.T("noOutput"));
        }

        void UpdateProgress()
        {
            var playing = engine.Progress();
            foreach (var pair in tiles)
            {
                double p;
                bool on = playing.TryGetValue(pair.Key, out p);
                pair.Value.Bar.Width = on ? pair.Value.Track.ActualWidth * p : 0;
                pair.Value.Button.BorderBrush = Paint(on ? "Accent" : "TileLine");
                AutomationProperties.SetItemStatus(pair.Value.Button, on ? L.T("playing") : "");
            }
        }

        // ---------- adding files ----------

        void BrowseFiles()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                Filter = L.T("audioFiles") + "|" + string.Join(";", Settings.Extensions.Select(x => "*" + x))
            };
            if (dialog.ShowDialog(this) == true) AddFiles(dialog.FileNames);
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null) AddFiles(files);
        }

        public void AddFiles(IEnumerable<string> paths)
        {
            bool skipped = false;
            foreach (var path in paths)
            {
                if (!Settings.Extensions.Contains(Path.GetExtension(path).ToLowerInvariant())) { skipped = true; continue; }
                if (settings.Sounds.Any(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
                var sound = new Sound { Path = path, Name = Path.GetFileNameWithoutExtension(path) };
                if (section == Favorites) sound.Favorite = true;
                else if (section != All) sound.Category = section;
                settings.Sounds.Add(sound);
                Measure(sound);
            }
            if (skipped) ShowError(L.T("unsupported"));
            Changed();
        }

        void Measure(Sound sound)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                double seconds = 0;
                string error = null;
                try { seconds = Padline.Clip.Measure(sound.Path); }
                catch (Exception) { error = L.T("badFile"); }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    sound.Seconds = seconds;
                    if (error != null) ShowError(sound.Name + ": " + error);
                    SaveSoon(); RefreshTiles();
                }));
            });
        }

        // ---------- keyboard ----------

        void OnPreviewKey(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (captureKey != null && key != Key.Escape && key != Key.Tab && !(key == Key.Enter || key == Key.Space))
            {
                e.Handled = true;
                if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt || key == Key.LeftShift
                    || key == Key.RightShift || key == Key.LWin || key == Key.RWin) return;
                var m = Keyboard.Modifiers;
                captureKey(key, (m.HasFlag(ModifierKeys.Alt) ? 1 : 0) | (m.HasFlag(ModifierKeys.Control) ? 2 : 0)
                    | (m.HasFlag(ModifierKeys.Shift) ? 4 : 0) | (m.HasFlag(ModifierKeys.Windows) ? 8 : 0));
            }
            else if (key == Key.Escape && overlay.Visibility == Visibility.Visible) { e.Handled = true; CloseOverlay(); }
            else if (key == Key.Escape && search.IsKeyboardFocused) { e.Handled = true; search.Clear(); }
            else if (key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && overlay.Visibility != Visibility.Visible)
            { e.Handled = true; search.Focus(); search.SelectAll(); }
        }

        IntPtr OnMessage(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            Action action;
            if (message == 0x0312 && hotkeys.TryGetValue(w.ToInt32(), out action)) { action(); handled = true; }
            return IntPtr.Zero;
        }

        void UnregisterHotkeys()
        {
            var handle = new WindowInteropHelper(this).Handle;
            foreach (int id in hotkeys.Keys) Native.UnregisterHotKey(handle, id);
            hotkeys.Clear();
        }

        void RegisterHotkeys()
        {
            UnregisterHotkeys();
            var busy = new List<string>();
            if (settings.StopKey != null) Register(settings.StopKey, () => engine.Stop(null), busy);
            foreach (var s in settings.Sounds)
            {
                var sound = s;
                if (sound.Hotkey != null) Register(sound.Hotkey, () => Toggle(sound), busy);
            }
            if (busy.Count > 0) ShowError(L.T("hotkeyBusy") + string.Join(", ", busy));
        }

        void Register(Hotkey key, Action action, List<string> busy)
        {
            int id = hotkeys.Count + 1;
            // 0x4000: holding the key down does not retrigger it
            if (Native.RegisterHotKey(new WindowInteropHelper(this).Handle, id, (uint)key.Modifiers | 0x4000u, (uint)key.Key)) hotkeys[id] = action;
            else busy.Add(key.ToString());
        }

        // ---------- dialogs, all drawn inside the window ----------

        void OpenOverlay(string title)
        {
            if (overlay.Visibility != Visibility.Visible) focusBeforeOverlay = Keyboard.FocusedElement;
            FinishDialog();
            dialog.Width = 500;
            captureKey = null;
            overlayBody.Children.Clear();
            overlayBody.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
            overlay.Visibility = Visibility.Visible;
        }

        void FinishDialog()
        {
            var finish = overlayClosed;
            overlayClosed = null;
            if (finish != null) finish();
        }

        void CloseOverlay()
        {
            FinishDialog();
            overlay.Visibility = Visibility.Collapsed;
            if (captureKey != null) { captureKey = null; RegisterHotkeys(); }
            if (focusBeforeOverlay != null) focusBeforeOverlay.Focus();
        }

        void FocusLater(UIElement element) { Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => element.Focus())); }

        Button Action(string text, string style, Action action)
        {
            var b = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0) };
            if (style != null) b.Style = (Style)FindResource(style);
            if (action != null) b.Click += (s, e) => action();
            return b;
        }

        void Actions(params Button[] buttons)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
            foreach (var b in buttons) row.Children.Add(b);
            overlayBody.Children.Add(row);
        }

        void Label(string text)
        {
            overlayBody.Children.Add(new TextBlock { Text = text, Foreground = Paint("Muted"), Margin = new Thickness(0, 10, 0, 6), TextWrapping = TextWrapping.Wrap });
        }

        // done returns an error to show, or null when everything is fine.
        void Ask(string title, string label, string value, Func<string, string> done, params UIElement[] extra)
        {
            OpenOverlay(title);
            var box = new TextBox { Text = value, MaxLength = 80, Tag = label };
            AutomationProperties.SetName(box, label);
            overlayBody.Children.Add(box);
            foreach (var x in extra) overlayBody.Children.Add(x);
            var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Paint("Danger"), Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
            AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Assertive);
            overlayBody.Children.Add(problem);
            Action accept = () =>
            {
                string t = box.Text.Trim();
                if (t.Length == 0) return;
                problem.Text = done(t) ?? "";
                problem.Visibility = problem.Text == "" ? Visibility.Collapsed : Visibility.Visible;
                if (problem.Text == "") CloseOverlay(); else box.Focus();
            };
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; accept(); } };
            Actions(Action(L.T("cancel"), null, CloseOverlay), Action(L.T("ok"), "Primary", accept));
            box.SelectAll();
            FocusLater(box);
        }

        void AskVolume(Sound sound)
        {
            OpenOverlay(L.T("volume"));
            Label(sound.Name);
            overlayBody.Children.Add(VolumeSlider(L.T("volume"), sound.Volume, 2, v => { sound.Volume = v; SaveSoon(); }));
            var close = Action(L.T("close"), "Primary", CloseOverlay);
            Actions(Action(L.T("play"), "Outline", () => Toggle(sound)), close);
            FocusLater(close);
        }

        UIElement VolumeSlider(string name, double value, double max, Action<double> changed)
        {
            var row = new DockPanel();
            var number = new TextBlock { Text = value.ToString("P0"), Width = 56, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(number, Dock.Right);
            var slider = new Slider { Maximum = max, Value = value };
            AutomationProperties.SetName(slider, name);
            slider.ValueChanged += (s, e) => { number.Text = e.NewValue.ToString("P0"); changed(e.NewValue); };
            row.Children.Add(number);
            row.Children.Add(slider);
            return row;
        }

        void AskHotkey(string title, Hotkey current, Action<Hotkey> done)
        {
            OpenOverlay(title);
            Label(L.T("pressKeys"));
            var shown = new TextBlock { Text = current == null ? L.T("notSet") : current.ToString(), FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Paint("Accent"), Margin = new Thickness(0, 6, 0, 6) };
            AutomationProperties.SetLiveSetting(shown, AutomationLiveSetting.Polite);
            var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Paint("Danger"), MinHeight = 38 };
            overlayBody.Children.Add(shown);
            overlayBody.Children.Add(problem);
            var chosen = current;
            Action<Hotkey> finish = k => { CloseOverlay(); done(k); RegisterHotkeys(); };
            var save = Action(L.T("ok"), "Primary", () => finish(chosen));
            Actions(Action(L.T("clear"), null, () => finish(null)), Action(L.T("cancel"), null, CloseOverlay), save);
            UnregisterHotkeys(); // so that existing hotkeys can be pressed here
            captureKey = (key, modifiers) =>
            {
                var next = new Hotkey { Modifiers = modifiers, Key = KeyInterop.VirtualKeyFromKey(key) };
                shown.Text = next.ToString();
                var owner = settings.Sounds.Where(s => next.Same(s.Hotkey) && s.Hotkey != current).Select(s => s.Name).FirstOrDefault();
                if (owner == null && settings.StopKey != current && next.Same(settings.StopKey)) owner = L.T("stopAll");
                problem.Text = (modifiers & ~4) == 0 && Hotkey.NeedsModifier(key) ? L.T("needModifier") : owner != null ? L.T("hotkeyUsed") + owner : "";
                save.IsEnabled = problem.Text == "";
                save.Opacity = save.IsEnabled ? 1 : 0.4;
                if (save.IsEnabled) chosen = next;
            };
            FocusLater(save);
        }

        void ShowGuide()
        {
            OpenOverlay(L.T("guideTitle"));
            overlayBody.Children.Add(new TextBlock { Text = L.T("guide"), TextWrapping = TextWrapping.Wrap, LineHeight = 22 });
            var open = Action(L.T("openSite"), "Primary", () => Process.Start(CableSite));
            Actions(Action(L.T("close"), null, CloseOverlay), open);
            FocusLater(open);
        }

        void Choice<T>(string label, IEnumerable<KeyValuePair<T, string>> options, T selected, Action<T> changed)
        {
            Label(label);
            var box = new ComboBox();
            AutomationProperties.SetName(box, label);
            foreach (var o in options)
            {
                var item = new ComboBoxItem { Content = o.Value, Tag = o.Key };
                box.Items.Add(item);
                if (Equals(o.Key, selected)) box.SelectedItem = item;
            }
            if (box.SelectedIndex < 0) box.SelectedIndex = 0;
            box.SelectionChanged += (s, e) => { changed((T)((ComboBoxItem)box.SelectedItem).Tag); SaveSoon(); };
            overlayBody.Children.Add(box);
        }

        static KeyValuePair<T, string> Option<T>(T value, string text) { return new KeyValuePair<T, string>(value, text); }

        void DeviceChoice(string label, IEnumerable<Device> devices, string selected, Action<string> changed)
        {
            var options = new List<KeyValuePair<string, string>> { Option((string)null, L.T("default")) };
            options.AddRange(devices.Select(d => Option(d.Id, d.Name)));
            Choice(label, options, selected, id => { changed(id); RestartAudio(); });
        }

        // ---------- microphone connection ----------

        void ConnectionChoice(List<Device> microphones)
        {
            Label(L.T("soundMic"));
            var row = new DockPanel();
            var connect = Action("", "Primary", null);
            DockPanel.SetDock(connect, Dock.Right);
            row.Children.Add(connect);
            var box = new ComboBox();
            AutomationProperties.SetName(box, L.T("soundMic"));
            var suggested = Devices.Pick(Devices.Capture, null);
            foreach (var d in microphones)
            {
                var item = new ComboBoxItem { Content = d.Name, Tag = d };
                box.Items.Add(item);
                if (MicEffect.Installed ? MicEffect.IsOn(d) : suggested != null && d.Id == suggested.Id) box.SelectedItem = item;
            }
            // Choosing changes nothing by itself: connecting restarts audio, so it needs a button.
            System.Action update = () =>
            {
                var chosen = box.SelectedItem as ComboBoxItem;
                bool on = chosen != null && MicEffect.IsOn((Device)chosen.Tag);
                bool old = on && MicEffect.IsOutdated((Device)chosen.Tag);
                connect.Content = L.T(old ? "update" : on ? "connected" : "connect");
                connect.IsEnabled = chosen != null && (!on || old);
                connect.Opacity = connect.IsEnabled ? 1 : 0.5;
            };
            box.SelectionChanged += (s, e) => update();
            connect.Click += (s, e) => RunInstaller((Device)((ComboBoxItem)box.SelectedItem).Tag);
            update();
            row.Children.Add(box);
            overlayBody.Children.Add(row);
            Label(L.T(microphones.Count == 0 ? "noMics" : "connectHint"));
            if (MicEffect.Installed)
            {
                var off = new Button { Content = L.T("disconnect"), Style = (Style)FindResource("Outline") };
                off.Click += (s, e) => RunInstaller(null);
                var check = new Button { Content = L.T("testMic"), Style = (Style)FindResource("Outline"), Margin = new Thickness(0, 0, 0, 8) };
                check.Click += (s, e) =>
                {
                    var d = microphones.FirstOrDefault(MicEffect.IsOn);
                    if (d != null) WorkOnMicrophone("testing", "testingText", d, null);
                };
                overlayBody.Children.Add(check);
                overlayBody.Children.Add(off);
            }
        }

        // Connects the effect to a microphone; null removes it.
        void RunInstaller(Device device)
        {
            string script = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "install.ps1");
            if (!File.Exists(script)) { ShowResult(L.T("noInstaller")); return; }
            WorkOnMicrophone(device == null ? "disconnecting" : "connecting", "confirmUac", device, () => MicEffect.Install(script, device));
        }

        // Runs an action in the background, then tests the microphone if there is one, and shows the result.
        void WorkOnMicrophone(string title, string text, Device device, Func<string> action)
        {
            if (installing) return;
            installing = true;
            OpenOverlay(L.T(title));
            overlayBody.Children.Add(new TextBlock { Text = L.T(text), TextWrapping = TextWrapping.Wrap });
            engine.Dispose(); // the installer and the test need the shared file for themselves
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                string message = null, report = null;
                bool ok = false;
                try
                {
                    message = action == null ? null : action();
                    if (message == null && device != null) message = MicEffect.Test(device, out ok, out report);
                    else if (message == null) { ok = true; message = L.T("disconnected"); }
                }
                catch (Exception e) { message = e.Message; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    installing = false;
                    RestartAudio();
                    ShowResult(message, ok, report);
                }));
            });
        }

        void ShowResult(string message, bool ok = false, string report = null)
        {
            OpenOverlay(L.T(ok ? "done" : "failed"));
            overlayBody.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 22 });
            var close = Action(L.T("close"), "Primary", CloseOverlay);
            var buttons = new List<Button>();
            if (report != null)
            {
                Button copy = null;
                copy = Action(L.T("copyReport"), "Outline", () =>
                {
                    try { Clipboard.SetText(report); copy.Content = L.T("copied"); }
                    catch (System.Runtime.InteropServices.ExternalException e) { ShowError(e.Message); }
                });
                buttons.Add(copy);
            }
            buttons.Add(Action(L.T("settings"), null, ShowSettings));
            buttons.Add(close);
            Actions(buttons.ToArray());
            FocusLater(close);
        }

        // ---------- renaming ----------

        void AskRename(Sound sound)
        {
            var file = new CheckBox { Content = L.T("renameFile"), IsChecked = settings.RenameFiles, Margin = new Thickness(0, 10, 0, 0) };
            var hint = new TextBlock { Foreground = Paint("Muted"), TextWrapping = TextWrapping.Wrap, Text = sound.Path };
            Ask(L.T("rename"), L.T("name"), sound.Name, name =>
            {
                if (file.IsChecked == true)
                {
                    engine.Stop(sound.Id);
                    string oldPath = sound.Path, newPath, error = FileNames.Rename(oldPath, name, out newPath);
                    if (error != null) return error;
                    engine.Forget(oldPath);
                    sound.Path = newPath;
                }
                settings.RenameFiles = file.IsChecked == true;
                sound.Name = name;
                Changed();
                if (tiles.ContainsKey(sound.Id)) focusBeforeOverlay = tiles[sound.Id].Button;
                return null;
            }, file, hint);
        }

        public void ShowSettings() { ShowSettings(null); }

        void ShowSettings(string focusOn)
        {
            OpenOverlay(L.T("settings"));
            var render = Devices.List(Devices.Render);
            var microphones = Devices.List(Devices.Capture).Where(d => !d.IsCable).ToList();
            ConnectionChoice(microphones);
            DeviceChoice(L.T("headphones"), render.Where(d => !d.IsCable), settings.MonitorId, id => settings.MonitorId = id);
            if (engine.CableDevice != null)
            {
                // Only the cable needs Padline to forward the voice.
                DeviceChoice(L.T("mic"), microphones, settings.MicId, id => settings.MicId = id);
                Label(L.T("voice"));
                overlayBody.Children.Add(VolumeSlider(L.T("voice"), settings.VoiceVolume, 2, v => { settings.VoiceVolume = v; engine.ApplyVolumes(); SaveSoon(); }));
                DeviceChoice(L.T("cable"), render.Where(d => d.IsCable), settings.CableId, id => settings.CableId = id);
            }
            Label(L.T("stopKey"));
            var stop = new Button { Content = settings.StopKey == null ? L.T("notSet") : settings.StopKey.ToString(), Style = (Style)FindResource("Outline") };
            stop.Click += (s, e) => AskHotkey(L.T("stopKey"), settings.StopKey, k => { settings.StopKey = k; SaveSoon(); });
            overlayBody.Children.Add(stop);
            Choice(L.T("language"), new[] { Option("uk", "Українська"), Option("en", "English") }, settings.Language, x =>
            {
                settings.Language = L.Language = x;
                ApplyTexts();
                ReopenSettings(L.T("language"));
            });
            Choice(L.T("theme"), Theme.Modes.Select(x => Option(x, L.T(x))), settings.Theme, x => { settings.Theme = x; ApplyTheme(); ReopenSettings(L.T("theme")); });
            Choice(L.T("accent"), Theme.Accents.Select(x => Option(x, L.T(x))), settings.Accent, x => { settings.Accent = x; ApplyTheme(); ReopenSettings(L.T("accent")); });
            Choice(L.T("scale"), new[] { 1.0, 1.15, 1.3, 1.5 }.Select(x => Option(x, x.ToString("P0"))), settings.Scale, x => { settings.Scale = x; ApplyScale(); });
            Check(L.T("overlap"), settings.Overlap, x => settings.Overlap = x);
            Check(L.T("tray"), settings.CloseToTray, x => settings.CloseToTray = x);
            var close = Action(L.T("close"), "Primary", CloseOverlay);
            Actions(close);
            var boxes = overlayBody.Children.OfType<ComboBox>();
            FocusLater(boxes.FirstOrDefault(x => AutomationProperties.GetName(x) == focusOn) ?? boxes.First());
        }

        void Check(string text, bool value, Action<bool> changed)
        {
            var box = new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 10, 0, 0) };
            box.Click += (s, e) => { changed(box.IsChecked == true); SaveSoon(); };
            overlayBody.Children.Add(box);
        }

        // Used by --screenshot.
        public void Capture(string path)
        {
            UpdateLayout();
            var image = new RenderTargetBitmap((int)(root.ActualWidth * settings.Scale), (int)(root.ActualHeight * settings.Scale), 96, 96, PixelFormats.Pbgra32);
            image.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var f = File.Create(path)) encoder.Save(f);
        }
        public void Preview(string what)
        {
            if (what == "settings") ShowSettings();
            if (what == "colors") { ShowSettings(); overlayBody.Children.OfType<ComboBox>().First(x => AutomationProperties.GetName(x) == L.T("accent")).BringIntoView(); }
            if (what == "guide") ShowGuide();
            if (what == "rename") AskRename(settings.Sounds[0]);
            if (what == "trim") AskTrim(settings.Sounds[0]);
            if (what == "hotkey") AskHotkey("Alarm01", null, k => { });
        }
        public void CloseNow() { Quit(); }
    }
}
