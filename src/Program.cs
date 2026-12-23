using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;

[assembly: AssemblyTitle("Padline")]
[assembly: AssemblyProduct("Padline")]
[assembly: AssemblyVersion("0.2.0.0")]

namespace Padline
{
    static class Program
    {
        public static Icon AppIcon;

        public static object LoadXaml(string name)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) return XamlReader.Load(s);
        }

        public static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 1 && args[0] == "--selftest") return SelfTest.Run(args[1], args.Skip(2).ToArray());
            if (args.Length > 1 && args[0] == "--inject") return SelfTest.Inject(args[1]);
            bool screenshot = args.Length > 1 && args[0] == "--screenshot";

            bool first;
            string instance = Settings.Folder.ToLowerInvariant().GetHashCode().ToString("x"); // one window per library
            using (new Mutex(true, "Padline.SingleInstance." + instance, out first))
            using (var reveal = new EventWaitHandle(false, EventResetMode.AutoReset, "Padline.Reveal." + instance))
            {
                if (!first && !screenshot) { reveal.Set(); return 0; }
                AppIcon = new Icon(Resource("padline.ico"), System.Windows.Forms.SystemInformation.SmallIconSize);
                var app = new Application();
                app.Resources = (ResourceDictionary)LoadXaml("Theme.xaml");
                var window = new MainWindow(Settings.Load());
                if (screenshot)
                {
                    // --screenshot out.png [settings|guide|hotkey|main] [files to add]
                    window.Loaded += (s, e) =>
                    {
                        window.AddFiles(args.Skip(3));
                        if (args.Length > 2) window.Preview(args[2]);
                        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                        timer.Tick += (x, y) => { timer.Stop(); window.Capture(args[1]); window.CloseNow(); };
                        timer.Start();
                    };
                }
                else
                {
                    var listener = new Thread(() =>
                    {
                        while (true) { reveal.WaitOne(); window.Dispatcher.BeginInvoke(new Action(window.Reveal)); }
                    }) { IsBackground = true };
                    listener.Start();
                }
                app.Run(window);
                return 0;
            }
        }
    }
}
