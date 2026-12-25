using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VenusControl
{
    static class Tests
    {
        static int _fail;
        static void Check(string name, bool ok) { Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name); if (!ok) _fail++; }

        // Tests.exe logic <image>   |   Tests.exe ui <image> <outdir>   |   Tests.exe device
        [STAThread]
        static int Main(string[] a)
        {
            if (a[0] == "logic") Logic(File.ReadAllBytes(a[1]));
            if (a[0] == "ui") Shots(File.ReadAllBytes(a[1]), a[2]);
            if (a[0] == "device") Device();
            if (a[0] == "live") Live();
            if (a[0] == "rates") Rates();
            Console.WriteLine(_fail == 0 ? "ALL PASSED (" + a[0] + ")" : _fail + " FAILED (" + a[0] + ")");
            return _fail;
        }

        static void Logic(byte[] img)
        {
            Check("every DPI step survives encode/decode", Enumerable.Range(Dpi.Min, Dpi.Max).All(i => { var e = Dpi.Encode(i); return Dpi.Decode(e[0], e[1]) == i; }));
            Check("DPI values only rise", Enumerable.Range(Dpi.Min, Dpi.Max - 1).All(i => Dpi.Value(i + 1) > Dpi.Value(i)));
            int o = Layout.Stage(0, 0);
            Check("this mouse's stages read 1000/2000/4000/8200/16400", string.Join("/", Enumerable.Range(0, 5).Select(i => Dpi.Value(Dpi.Decode(img[o + 6 * i + 1], img[o + 6 * i + 2])))) == "1000/2000/4000/8200/16400");
            Check("polling rates match the vendor software (125/125/500/500/500)", string.Join("/", Enumerable.Range(0, 5).Select(p => 1000 / img[Mouse.PollingAddress(p)])) == "125/125/500/500/500");
            Check("polling codes are 8/4/2/1", Mouse.PollingRates.Select(h => (int)Mouse.PollingCode(h)).SequenceEqual(new[] { 8, 4, 2, 1 }));
            bool known = true;
            for (int p = 0; p < 5; p++) for (int i = 0; i < 20; i++)
                {
                    var b = img.Skip(Layout.Button(p, i)).Take(4).ToArray();
                    string d = Actions.Describe(b, n => "#" + n);
                    if (d.StartsWith("Other")) { known = false; Console.WriteLine("   unknown: P" + (p + 1) + " " + i + " " + d); }
                    if (Actions.IsMacro(b)) { int mode = (b[1] & 0x80) != 0 ? 1 : (b[1] & 0x40) != 0 ? 2 : 0; if (!Actions.Macro(b[1] & 0x3F, mode, b[2] + 256 * b[3]).SequenceEqual(b)) { known = false; Console.WriteLine("   macro differs"); } }
                }
            Check("every button on this mouse is understood", known);
            bool same = true;
            for (int m = 0; m < Layout.MacroCount; m++)
            {
                var copy = (byte[])img.Clone(); var st = Macros.Read(img, m);
                Macros.Write(copy, m, st);
                if (!copy.Skip(Layout.Macro(m)).Take(st.Count * 3).SequenceEqual(img.Skip(Layout.Macro(m)).Take(st.Count * 3)) || st.Any(s => s.ToString().StartsWith("Other")) || Macros.Stuck(st).Count > 0) { same = false; Console.WriteLine("   macro " + m); }
            }
            Check("every macro survives read/write and releases its keys", same);
            char bad; var typed = Keys.Type("Ab 1", out bad);
            Check("text becomes key presses that are all released", typed != null && typed.Count >= 8 && typed.Count(s => s.Op == 0x84) == typed.Count(s => s.Op == 4) && Macros.Stuck(typed).Count == 0);
            Check("a character without a key is refused", Keys.Type("a\u4E2D", out bad) == null && bad == (char)0x4E2D);
            Check("stuck keys are caught", Macros.Stuck(new[] { Step.Down(4), Step.Delay(1) }).Count == 1);
            var r = new Random(1); bool ok = true;
            for (int t = 0; t < 2000; t++)
            {
                var w = (byte[])img.Clone();
                for (int k = 0; k < 1 + t % 40; k++) w[r.Next(w.Length)] ^= (byte)r.Next(1, 256);
                var applied = (byte[])img.Clone();
                foreach (var d in Mouse.Diff(img, w))
                {
                    if (d[1] - d[0] > 56 || d[0] % 2 != 0 || d[0] < 0x32 || (d[0] < 0x40 && d[1] > 0x3C) || (d[0] < 0x448 && d[1] > 0x3C0) || (d[0] >= 0x448 && d[0] < 0x478 && d[1] > 0x470)) ok = false;
                    Array.Copy(w, d[0], applied, d[0], d[1] - d[0]);
                }
                if (Mouse.Diff(applied, w).Count != 0) ok = false;
            }
            Check("writes stay in allowed regions, fit a packet and miss nothing (2000 random edits)", ok);
            Check("a junk file is refused as a backup", !Ui.ValidBackup(new byte[Mouse.ImageSize]) && !Ui.ValidBackup(new byte[10]) && Ui.ValidBackup(img));
        }

        static void Shots(byte[] img, string dir)
        {
            Directory.CreateDirectory(dir);
            var ui = new Ui(System.IO.Path.Combine(dir, "data"));
            ui.LoadImage(img, 0);
            ui.Window.ShowInTaskbar = false; ui.Window.WindowStartupLocation = WindowStartupLocation.Manual; ui.Window.Left = -5000; ui.Window.ShowActivated = false;
            ui.Window.Show();
            var tabs = (TabControl)ui.Window.FindName("Tabs");
            foreach (var weight in new[] { FontWeights.Normal, FontWeights.Medium, FontWeights.Bold })
            {
                GlyphTypeface gt; bool ok = new Typeface(ui.Window.FontFamily, FontStyles.Normal, weight, FontStretches.Normal).TryGetGlyphTypeface(out gt);
                Check("built-in Roboto is used for weight " + weight, ok && gt.FontUri.ToString().ToLower().Contains("roboto") && gt.StyleSimulations == StyleSimulations.None);
            }
            // Before anything is clicked: the first page must already be on screen.
            ui.Window.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check("Customize page is showing as soon as the window opens", tabs.SelectedIndex == 0 && ((FrameworkElement)ui.Window.FindName("Kind")).IsVisible && ((FrameworkElement)ui.Window.FindName("SideGrid")).ActualWidth > 0);
            for (int i = 0; i < tabs.Items.Count; i++)
            {
                tabs.SelectedIndex = i;
                ui.Window.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                if (i == 3) { var sl = (ListBox)ui.Window.FindName("StepList"); sl.SelectedItems.Add(sl.Items[1]); Pump(ui); }
                var root = (FrameworkElement)ui.Window.Content;
                double left = ((FrameworkElement)ui.Window.FindName("NavMouse")).TranslatePoint(new Point(0, 0), ui.Window).X, right = ((FrameworkElement)ui.Window.FindName("WinClose")).TranslatePoint(new Point(46, 0), ui.Window).X;
                Check("page " + i + " fits the window (" + left + " to " + right + " of " + ui.Window.ActualWidth + ")", left >= 0 && right <= ui.Window.ActualWidth + 1);
                var v = new DrawingVisual();
                using (var dc = v.RenderOpen()) { var rect = new Rect(0, 0, root.ActualWidth, root.ActualHeight); dc.DrawRectangle(ui.Window.Background, null, rect); dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = rect }, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight)); }
                var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(v);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                using (var f = File.Create(System.IO.Path.Combine(dir, "tab" + i + ".png"))) enc.Save(f);
            }
            Check("all tabs rendered", tabs.Items.Count == 5);
            ((RadioButton)ui.Window.FindName("NavMouse")).IsChecked = true;
            ((RadioButton)ui.Window.FindName("PillCustomize")).IsChecked = true;
            Check("Customize pill opens its page", tabs.SelectedIndex == 0);
            ((RadioButton)ui.Window.FindName("PillLighting")).IsChecked = true;
            Check("Lighting pill opens its page", tabs.SelectedIndex == 2);
            ((RadioButton)ui.Window.FindName("NavMacro")).IsChecked = true;
            Check("Macro tab opens its page", tabs.SelectedIndex == 3);
            ((RadioButton)ui.Window.FindName("NavMouse")).IsChecked = true;
            Check("Mouse tab returns to the last mouse page", tabs.SelectedIndex == 2);
            var pb = (ComboBox)ui.Window.FindName("ProfileBox");
            pb.SelectedIndex = 1;
            Check("profile picker switches profile", ((TextBox)ui.Window.FindName("Hex")).Text == "#0000FF");
            string hex1 = ((TextBox)ui.Window.FindName("Hex")).Text;
            ui.ShowActive(0); string hex0 = ((TextBox)ui.Window.FindName("Hex")).Text;
            Check("picker and page follow a switch made on the mouse", pb.SelectedIndex == 0 && hex0 != hex1);
            ui.ShowActive(-1); Check("unplugging keeps the profile on screen", pb.SelectedIndex == 0);
            ui.RenameProfile(1, "Aion");
            Check("profile name shows in the picker", pb.Items[1].ToString() == "Aion" && pb.SelectedIndex == 0);
            Check("profile name is kept for next time", File.ReadAllLines(System.IO.Path.Combine(dir, "data", "profile-names.txt"))[1] == "Aion");
            ui.RenameProfile(1, " "); Check("empty name goes back to Profile 2", pb.Items[1].ToString() == "Profile 2");
            MacroPage(ui);
            // Drive the real controls and confirm what they put in memory.
            var kind = (ComboBox)ui.Window.FindName("Kind");
            kind.SelectedItem = kind.Items.Cast<object>().First(x => x.ToString() == "Volume up");
            var save = (TextBlock)ui.Window.FindName("Status");
            Check("changing an action marks unsaved changes", save.Text == "You have unsaved changes.");
            kind.SelectedItem = kind.Items.Cast<object>().First(x => x.ToString() == "Macro");
            Check("choosing Macro shows its options", ((FrameworkElement)ui.Window.FindName("MacroPanel")).Visibility == Visibility.Visible);
            ((Button)ui.Window.FindName("Revert")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("discard returns to a clean state", save.Text == "No unsaved changes.");
            ui.Window.Close();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        static void Pump(Ui ui) { ui.Window.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle); }
        static void Click(Ui ui, string n) { ((Button)ui.Window.FindName(n)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(ui); }
        static void Press(Ui ui, int scan, bool down)
        {
            var h = new System.Windows.Interop.WindowInteropHelper(ui.Window).Handle;
            PostMessage(h, down ? 0x100 : 0x101, IntPtr.Zero, new IntPtr((down ? 1L : 0xC0000001L) | ((long)scan << 16))); Pump(ui);
        }
        static string Text(ListBox l) { return string.Join(" ", l.Items.Cast<Step>().Select(s => (s.IsDelay ? "" : s.Op == 0x84 ? "+" : "-") + s.Label)); }

        // Uses the macro page the way a person would; key presses go only to this test window.
        static void MacroPage(Ui ui)
        {
            ((RadioButton)ui.Window.FindName("NavMacro")).IsChecked = true; Pump(ui);
            var l = (ListBox)ui.Window.FindName("StepList"); var box = (ComboBox)ui.Window.FindName("MacroBox");
            string a = Keys.Name(4), b = Keys.Name(5); int macros = box.Items.Count; string original = Text(l);
            Check("New Macro opens an empty macro", ui.NewMacro("Test") && l.Items.Count == 0 && box.SelectedItem.ToString() == "Test" && box.Items.Count == macros + 1);
            Click(ui, "Record"); Press(ui, 0x1E, true); Press(ui, 0x1E, false); Click(ui, "Record");
            string one = "+" + a + " 0.01s -" + a; Check("recording captures keys: " + Text(l), Text(l) == one);
            Click(ui, "Record"); Press(ui, 0x30, true); Click(ui, "Record");
            string two = one + " 0.01s +" + b + " 0.01s -" + b; Check("recording again adds to the end and releases held keys: " + Text(l), Text(l) == two);
            Click(ui, "Undo"); Check("undo takes back the whole recording", Text(l) == one);
            Click(ui, "Redo"); Check("redo brings it back", Text(l) == two);
            l.SelectedIndex = 0; Click(ui, "AddDelay"); Check("a delay is added after the selected step", Text(l).StartsWith("+" + a + " 0.1s 0.01s"));
            var d = (TextBox)ui.Window.FindName("StepDelay"); d.Text = "0,3"; d.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent)); Pump(ui);
            Check("the selected delay can be edited, comma or dot", Text(l).StartsWith("+" + a + " 0.3s 0.01s") && ((TextBlock)ui.Window.FindName("MacroTime")).Text == "0.330s");
            Click(ui, "StepDel"); Check("delete removes only the selected step", Text(l) == two);
            l.SelectedIndex = -1; Click(ui, "AddKey"); Press(ui, 0x1E, true); Press(ui, 0x1E, false); Check("Keyboard function adds the pressed key", Text(l) == two + " 0.01s " + one);
            l.SelectedIndex = 0; ((ComboBox)ui.Window.FindName("StepKey")).SelectedIndex = 1; Pump(ui); Check("a step can be changed to another key", Text(l).StartsWith("+" + b + " "));
            Click(ui, "Undo"); Click(ui, "AddMacro"); var m = ((Button)ui.Window.FindName("AddMacro")).ContextMenu;
            Check("Macro lists the other macros", m != null && m.Items.Count == macros); if (m != null) m.IsOpen = false;
            ui.DeleteMacro(); Pump(ui); Check("deleting returns to the first macro, unchanged", box.Items.Count == macros && Text(l) == original);
            string name = box.SelectedItem.ToString(); ui.DeleteMacro();
            Click(ui, "Revert"); Check("discard brings a deleted macro back with its name", box.Items.Cast<object>().Any(x => x.ToString() == name) && ((TextBlock)ui.Window.FindName("Status")).Text == "No unsaved changes.");
            ((RadioButton)ui.Window.FindName("NavMouse")).IsChecked = true; Pump(ui);
        }

        // Keeps the window running until the condition holds or time is up.
        static bool Wait(Ui ui, Func<bool> ok, int ms = 3000)
        {
            var c = System.Diagnostics.Stopwatch.StartNew();
            while (c.ElapsedMilliseconds < ms) { Pump(ui); if (ok()) return true; System.Threading.Thread.Sleep(30); }
            return false;
        }

        // Starts the window the way Program.Main does, with the real mouse. Switches profiles, then switches back.
        static void Live()
        {
            var app = new Application(); var ui = new Ui(); ui.Start();
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                Check("mouse loaded: " + ((TextBlock)ui.Window.FindName("Status")).Text, ((TextBlock)ui.Window.FindName("Status")).Text == "Loaded from the mouse.");
                var pb = (ComboBox)ui.Window.FindName("ProfileBox"); int was = Mouse.ReadActiveProfile(); var memory = Mouse.ReadImage();
                Check("picker opens on the mouse's own profile", pb.SelectedIndex == was);
                try
                {
                    foreach (int p in Enumerable.Range(1, 4).Select(i => (was + i) % 5))
                    {
                        pb.SelectedIndex = p; Check("picking profile " + (p + 1) + " switches the mouse", Wait(ui, () => Mouse.ReadActiveProfile() == p));
                    }
                    Wait(ui, () => false, 2500); Check("the pick stays put after the next check of the mouse", pb.SelectedIndex == (was + 4) % 5 && Mouse.ReadActiveProfile() == pb.SelectedIndex);
                    pb.SelectedIndex = (was + 1) % 5; pb.SelectedIndex = (was + 2) % 5; pb.SelectedIndex = (was + 3) % 5;
                    Wait(ui, () => false, 1000); Check("quick picks end on the last one", Mouse.ReadActiveProfile() == (was + 3) % 5 && pb.SelectedIndex == (was + 3) % 5);
                }
                finally { Mouse.SetActiveProfile(was); }
                Check("picker follows when the mouse changes profile", Wait(ui, () => pb.SelectedIndex == was, 5000));
                Check("switching changed no settings", Mouse.Diff(memory, Mouse.ReadImage()).Count == 0 && ((TextBlock)ui.Window.FindName("Status")).Text == "Loaded from the mouse.");
                Check("current polling rate shown: " + ((ComboBox)ui.Window.FindName("Polling")).SelectedItem, ((ComboBox)ui.Window.FindName("Polling")).SelectedItem != null);
                Check("Customize page visible without clicking", ((FrameworkElement)ui.Window.FindName("Kind")).IsVisible && ((FrameworkElement)ui.Window.FindName("SideGrid")).IsVisible);
                Check("tray text: " + ui.TrayText.Replace("\n", " / "), ui.TrayText.Contains("Active: "));
                ui.Window.WindowState = WindowState.Minimized;
                Check("minimizing hides the window in the tray", !ui.Window.IsVisible);
                ui.Open(); Check("opening from the tray brings it back", ui.Window.IsVisible && ui.Window.WindowState == WindowState.Normal);
                ui.Window.Close();
            };
            t.Start(); app.Run(ui.Window);
        }

        static void Device()
        {
            var before = Mouse.ReadImage();
            var t = (byte[])before.Clone();
            // Profile 5 only: DPI, a button, lighting; plus the empty macro slot 20.
            var e = Dpi.Encode(100); int o = Layout.Stage(4, 4); t[o + 1] = e[0]; t[o + 2] = e[1];
            Array.Copy(Actions.Key(1, 6), 0, t, Layout.Button(4, 17), 4);
            t[Layout.Light(4) + 1] ^= 0x10;
            t[Mouse.PollingAddress(4)] = Mouse.PollingCode(1000);
            Macros.Write(t, 19, Enumerable.Range(0, 33).SelectMany(i => new[] { i % 2 == 0 ? Step.Down(4) : Step.Up(4), Step.Delay(1) }).ToList());
            try { Check("DPI, button, lighting and a full 66-step macro save and read back", Mouse.Diff(Mouse.Apply(t, false), t).Count == 0); }
            finally { Check("mouse restored exactly", PutBack(before, t).SequenceEqual(before)); }
        }

        // Restores only the bytes this test changed, so a save made in the app meanwhile survives.
        static byte[] PutBack(byte[] before, byte[] changed)
        {
            var now = Mouse.ReadImage();
            for (int i = 0; i < now.Length; i++) if (changed[i] != before[i]) now[i] = before[i];
            return Mouse.Apply(now, false);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetCursorPos(out long p);

        static void Rates()
        {
            int a = Mouse.PollingAddress(Mouse.ReadActiveProfile());
            var before = Mouse.ReadImage(); var t = (byte[])before.Clone(); t[a] ^= 0xFF;   // marks the byte to restore
            try
            {
                foreach (int hz in new[] { 500, 1000, 250, 125 })
                {
                    var w = Mouse.ReadImage(); w[a] = Mouse.PollingCode(hz);
                    bool kept = Mouse.Apply(w, true)[a] == Mouse.PollingCode(hz);
                    long last, p; int moves = 0; GetCursorPos(out last);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < 2000) { GetCursorPos(out p); if (p != last) { moves++; last = p; } System.Threading.Thread.SpinWait(2000); }
                    Check(hz + " Hz saved, mouse still answering (pointer moved " + moves + " times in 2 s)", kept && Mouse.FindPath() != null);
                }
            }
            finally { Check("your polling rate is back", PutBack(before, t)[a] == before[a]); }
        }
    }
}
