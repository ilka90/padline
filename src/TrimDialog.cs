using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Padline
{
    // Choosing which part of a sound to play. The audio file itself is never changed.
    partial class MainWindow
    {
        void AskTrim(Sound sound)
        {
            OpenOverlay(L.T("trim"));
            dialog.Width = 760;
            Label(sound.Name);
            var place = new Border { Height = 150, Child = new TextBlock { Text = L.T("opening"), Foreground = Paint("Muted"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap } };
            overlayBody.Children.Add(place);
            var cancel = Action(L.T("cancel"), null, CloseOverlay);
            Actions(cancel);
            FocusLater(cancel);

            bool open = true;
            overlayClosed = () => open = false;
            var clip = new Clip { Path = sound.Path };
            clip.Finished += c =>
            {
                var peaks = c.Error == null ? c.Peaks() : null;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!open) return;
                    if (c.Error != null) ((TextBlock)place.Child).Text = c.Error.Message;
                    else if (c.Seconds <= 2 * WaveView.Shortest) ((TextBlock)place.Child).Text = L.T("tooShort");
                    else ShowTrim(sound, c, peaks);
                }));
            };
            clip.Start();
        }

        void ShowTrim(Sound sound, Clip clip, float[] peaks)
        {
            OpenOverlay(L.T("trim"));
            dialog.Width = 760;
            Label(sound.Name);
            sound.Seconds = clip.Seconds;
            var wave = new WaveView(peaks, clip.Seconds, sound.From, sound.To > 0 ? sound.To : clip.Seconds);
            overlayBody.Children.Add(wave);

            Voice voice = null;
            System.Action stop = () => { engine.StopPreview(); voice = null; };
            Action<double, double> listen = (from, to) =>
            {
                voice = engine.Preview(clip, from, to, sound.Volume);
                if (voice == null) ShowError(L.T("noOutput"));
            };
            Button play = null;
            play = Action(L.T("listen"), "Outline", () => { if (voice != null) stop(); else listen(wave.From, wave.To); });
            play.Margin = new Thickness(0);
            play.MinWidth = 120;
            wave.Clicked += t => listen(t, t >= wave.From && t < wave.To ? wave.To : clip.Seconds);

            var tools = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var zoomIn = Action("+", "Outline", () => wave.Zoom(0.5, wave.Active == 1 ? wave.From : wave.To));
            var zoomOut = Action("−", "Outline", () => wave.Zoom(2, wave.Active == 1 ? wave.From : wave.To));
            foreach (var pair in new[] { new { Button = zoomIn, Text = "zoomIn" }, new { Button = zoomOut, Text = "zoomOut" } })
            {
                pair.Button.ToolTip = L.T(pair.Text);
                pair.Button.MinWidth = 40;
                AutomationProperties.SetName(pair.Button, L.T(pair.Text));
            }
            var zoom = new StackPanel { Orientation = Orientation.Horizontal };
            zoom.Children.Add(zoomOut);
            zoom.Children.Add(zoomIn);
            DockPanel.SetDock(zoom, Dock.Right);
            tools.Children.Add(zoom);
            DockPanel.SetDock(play, Dock.Left);
            tools.Children.Add(play);
            var length = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Paint("Muted"), Margin = new Thickness(16, 0, 0, 0) };
            tools.Children.Add(length);
            overlayBody.Children.Add(tools);

            var fields = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            fields.ColumnDefinitions.Add(new ColumnDefinition());
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            fields.ColumnDefinitions.Add(new ColumnDefinition());
            var start = TimeField(fields, 0, L.T("start"), () => wave.From, wave.SetFrom);
            var end = TimeField(fields, 2, L.T("end"), () => wave.To, wave.SetTo);
            overlayBody.Children.Add(fields);
            overlayBody.Children.Add(new TextBlock { Text = L.T("trimHint"), Foreground = Paint("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) });

            System.Action show = () =>
            {
                start.Text = WaveView.Format(wave.From);
                end.Text = WaveView.Format(wave.To);
                length.Text = L.T("length") + WaveView.Format(wave.To - wave.From);
            };
            wave.Changed += show;
            show();

            EventHandler tick = (s, e) =>
            {
                if (voice != null && !engine.PreviewActive) voice = null;
                play.Content = L.T(voice != null ? "stop" : "listen");
                wave.Playhead = voice == null ? -1 : Math.Min(clip.Seconds, voice.Position / 2.0 / Padline.Clip.Rate);
            };
            var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
            timer.Tick += tick;
            timer.Start();
            overlayClosed = () => { timer.Stop(); stop(); };

            Actions(Action(L.T("wholeSound"), null, () => { stop(); wave.Reset(); }), Action(L.T("cancel"), null, CloseOverlay), Action(L.T("ok"), "Primary", () =>
            {
                Commit(start, () => wave.From, wave.SetFrom);
                Commit(end, () => wave.To, wave.SetTo);
                engine.Stop(sound.Id);
                engine.Forget(sound.Path);
                sound.From = wave.From;
                sound.To = wave.To >= clip.Seconds ? 0 : wave.To;
                engine.Prepare(sound);
                Changed();
                if (tiles.ContainsKey(sound.Id)) focusBeforeOverlay = tiles[sound.Id].Button;
                CloseOverlay();
            }));
            FocusLater(play);
        }

        TextBox TimeField(Grid grid, int column, string label, Func<double> get, Action<double> set)
        {
            var box = new TextBox { MaxLength = 12 };
            AutomationProperties.SetName(box, label);
            AutomationProperties.SetHelpText(box, L.T("timeHelp"));
            box.ToolTip = L.T("timeHelp");
            box.LostKeyboardFocus += (s, e) => Commit(box, get, set);
            box.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; Commit(box, get, set); box.SelectAll(); }
                if (e.Key != Key.Up && e.Key != Key.Down) return;
                e.Handled = true;
                Commit(box, get, set);
                double step = Keyboard.Modifiers == ModifierKeys.Shift ? 1 : Keyboard.Modifiers == ModifierKeys.Control ? 0.01 : 0.1;
                set(get() + (e.Key == Key.Up ? step : -step));
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = label, Foreground = Paint("Muted"), Margin = new Thickness(0, 8, 0, 6) });
            stack.Children.Add(box);
            Grid.SetColumn(stack, column);
            grid.Children.Add(stack);
            return box;
        }

        // Takes over a typed time; anything unreadable goes back to the current value.
        static void Commit(TextBox box, Func<double> get, Action<double> set)
        {
            double t;
            if (box.Text != WaveView.Format(get()) && WaveView.TryParse(box.Text, out t)) set(t);
            box.Text = WaveView.Format(get());
        }
    }
}
