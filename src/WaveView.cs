using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Padline
{
    // Picture of a sound with two handles that mark the part to keep. The time fields next to it do the same from the keyboard.
    class WaveView : FrameworkElement
    {
        public const double Shortest = 0.05; // seconds
        const double Side = 10, Reach = 14;
        readonly float[] peaks;
        readonly float loudest = 0.05f;
        readonly double seconds;
        double viewStart, viewLength, grab;
        int dragging; // 1 start, 2 end
        double playhead = -1;

        public double From { get; private set; }
        public double To { get; private set; }
        public int Active { get; private set; } // the handle changed last
        public event Action Changed;
        public event Action<double> Clicked;

        public WaveView(float[] peaks, double seconds, double from, double to)
        {
            this.peaks = peaks;
            this.seconds = viewLength = seconds;
            foreach (var p in peaks) loudest = Math.Max(loudest, p);
            Height = 150;
            ClipToBounds = true;
            Active = 1;
            From = Math.Max(0, Math.Min(from, seconds - Shortest));
            To = Math.Max(From + Shortest, Math.Min(to, seconds));
        }

        public double Playhead { set { if (value != playhead) { playhead = value; InvalidateVisual(); } } }

        public void SetFrom(double t) { From = Math.Max(0, Math.Min(t, To - Shortest)); Update(1, From); }
        public void SetTo(double t) { To = Math.Min(seconds, Math.Max(t, From + Shortest)); Update(2, To); }
        public void Reset() { From = 0; To = seconds; viewStart = 0; viewLength = seconds; Update(1, 0); }

        void Update(int handle, double visible)
        {
            Active = handle;
            // Follow the handle when it leaves the visible part
            if (visible < viewStart) viewStart = visible;
            else if (visible > viewStart + viewLength) viewStart = visible - viewLength;
            InvalidateVisual();
            if (Changed != null) Changed();
        }

        // factor below 1 shows less of the sound in more detail
        public void Zoom(double factor, double center)
        {
            double length = Math.Min(seconds, Math.Max(viewLength * factor, Math.Min(0.5, seconds)));
            double place = Math.Max(0, Math.Min(1, (center - viewStart) / viewLength));
            viewLength = length;
            Pan(center - place * length);
        }

        void Pan(double start) { viewStart = Math.Max(0, Math.Min(start, seconds - viewLength)); InvalidateVisual(); }

        double Plot { get { return Math.Max(1, ActualWidth - 2 * Side); } }
        double X(double t) { return Side + (t - viewStart) / viewLength * Plot; }
        double T(double x) { return viewStart + (x - Side) / Plot * viewLength; }

        int HandleAt(double x)
        {
            double a = Math.Abs(x - X(From)), b = Math.Abs(x - X(To));
            if (Math.Min(a, b) > Reach) return 0;
            if (Math.Abs(X(From) - X(To)) < 1) return x < X(From) ? 1 : 2; // together: pull them apart
            return a < b ? 1 : 2;
        }

        // Takes the handle under the pointer, or reports a click on the wave.
        public bool Press(double x)
        {
            dragging = HandleAt(x);
            if (dragging != 0) grab = (dragging == 1 ? From : To) - T(x);
            else if (Clicked != null) Clicked(Math.Max(0, Math.Min(seconds, T(x))));
            return dragging != 0;
        }

        public void Drag(double x) { if (dragging == 1) SetFrom(T(x) + grab); else if (dragging == 2) SetTo(T(x) + grab); }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (Press(e.GetPosition(this).X)) CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            double x = e.GetPosition(this).X;
            if (dragging == 0) { Cursor = HandleAt(x) != 0 ? Cursors.SizeWE : Cursors.Hand; return; }
            Drag(x);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { ReleaseMouseCapture(); }
        protected override void OnLostMouseCapture(MouseEventArgs e) { dragging = 0; }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Shift) Pan(viewStart - Math.Sign(e.Delta) * viewLength * 0.15);
            else Zoom(e.Delta > 0 ? 0.75 : 1 / 0.75, T(e.GetPosition(this).X));
            e.Handled = true;
        }

        Brush Paint(string key) { return (Brush)FindResource(key); }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight, a = X(From), b = X(To);
            dc.DrawRoundedRectangle(Paint("Raised"), null, new Rect(0, 0, w, h), 8, 8);
            double left = Math.Max(0, a), right = Math.Min(w, b);
            if (right > left) dc.DrawRectangle(Paint("Hover"), null, new Rect(left, 0, right - left, h));
            Brush kept = Paint("Accent"), cut = Paint("Track");
            const double step = 5, bar = 3;
            double perSecond = Padline.Clip.Rate / (double)Padline.Clip.PeakFrames;
            for (double x = Side; x + bar <= w - Side; x += step)
            {
                int i = Math.Max(0, (int)(T(x) * perSecond)), end = Math.Max(i + 1, (int)(T(x + step) * perSecond));
                float peak = 0;
                for (; i < end && i < peaks.Length; i++) if (peaks[i] > peak) peak = peaks[i];
                double size = Math.Max(2, peak / loudest * (h - 24));
                double middle = x + bar / 2;
                dc.DrawRoundedRectangle(middle >= a && middle <= b ? kept : cut, null, new Rect(x, (h - size) / 2, bar, size), 1.5, 1.5);
            }
            var ink = Paint("Ink");
            if (playhead >= 0) dc.DrawRectangle(ink, null, new Rect(X(playhead) - 0.5, 0, 1, h));
            foreach (double x in new[] { a, b })
            {
                dc.DrawRectangle(ink, null, new Rect(x - 1, 0, 2, h));
                dc.DrawRoundedRectangle(ink, null, new Rect(x - 5, h / 2 - 16, 10, 32), 4, 4);
            }
        }

        // ---------- times as text ----------

        public static string Format(double t)
        {
            long hundredths = (long)Math.Round(t * 100);
            return hundredths / 6000 + ":" + (hundredths / 100 % 60).ToString("00") + "." + (hundredths % 100).ToString("00");
        }

        // Accepts 83.4, 83,4 and 1:23.4
        public static bool TryParse(string text, out double t)
        {
            t = 0;
            var parts = text.Trim().Replace(',', '.').Split(':');
            double minutes = 0, rest;
            if (parts.Length > 2) return false;
            if (parts.Length == 2 && !double.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out minutes)) return false;
            if (!double.TryParse(parts[parts.Length - 1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out rest)) return false;
            t = minutes * 60 + rest;
            return true;
        }
    }
}
