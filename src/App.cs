using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

[assembly: AssemblyTitle("Venus Control")]
[assembly: AssemblyProduct("Venus Control")]
[assembly: AssemblyVersion("2.0.0.0")]

namespace VenusControl
{
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            bool first;
            using (new Mutex(true, "VenusControl.SingleInstance", out first))
            {
                var show = new EventWaitHandle(false, EventResetMode.AutoReset, "VenusControl.Show");
                if (!first)
                {
                    show.Set();   // a copy may be sitting in the tray: bring it forward instead
                    return;
                }
                var app = new Application();
                app.DispatcherUnhandledException += (s, e) =>
                {
                    MessageBox.Show(e.Exception.Message, "Venus Control", MessageBoxButton.OK, MessageBoxImage.Error);
                    e.Handled = true;
                };
                var ui = new Ui();
                ui.Start();
                ThreadPool.RegisterWaitForSingleObject(show, (s, t) => ui.Window.Dispatcher.BeginInvoke(new Action(ui.Open)), null, -1, false);
                app.Run(ui.Window);
            }
        }
    }

    class Item
    {
        public string Text; public int Id;
        public Item(string t, int id) { Text = t; Id = id; }
        public override string ToString() { return Text; }
    }

    /// <summary>
    /// The window edits a copy of the mouse's memory (_edit). Nothing reaches the mouse
    /// until Save, which writes only the bytes that differ and reads them back.
    /// </summary>
    public partial class Ui
    {
        public readonly Window Window;
        readonly string _folder;
        byte[] _mouse, _edit;
        string[] _names = new string[Layout.MacroCount];
        int _profile, _button = 6, _slot;
        bool _loading, _busy, _connected;
        Action<int, bool> _capture;             // receives (usage, isDown) while keys are being captured
        Stopwatch _clock;
        readonly Dictionary<int, TextBlock> _labels = new Dictionary<int, TextBlock>();
        readonly Slider[] _stage = new Slider[5];
        readonly TextBlock[] _stageText = new TextBlock[5];

        const int KindKey = 1000, KindMacro = 1001, KindFire = 1002, KindOther = 1003;

        // {mode byte, type byte}. The names marked "Effect" have not been identified by eye yet.
        static readonly int[][] EffectCodes = { new[] { 1, 1 }, new[] { 2, 1 }, new[] { 2, 3 }, new[] { 3, 1 }, new[] { 4, 1 }, new[] { 0, 0 } };
        static readonly string[] EffectNames = { "Steady color", "Breathing", "Effect 3", "Effect 4", "Effect 5", "Off" };

        T F<T>(string n) where T : class { return (T)Window.FindName(n); }
        ComboBox Cb(string n) { return F<ComboBox>(n); }
        TextBox Tb(string n) { return F<TextBox>(n); }

        public Ui() : this(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Venus Control")) { }

        public Ui(string folder)
        {
            _folder = folder;
            if (Application.ResourceAssembly == null) Application.ResourceAssembly = Assembly.GetExecutingAssembly();   // where the built-in font lives
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml"))
                Window = (Window)XamlReader.Load(s);
            LoadNames();
            LoadProfileNames();
            ComponentDispatcher.ThreadPreprocessMessage += OnMessage; Build();
            ShowStatus("Connecting...", false);
            Enable();
        }

        System.Windows.Forms.NotifyIcon _tray;
        WindowState _lastState = WindowState.Normal;
        public string TrayText { get { return _tray == null ? null : _tray.Text; } }

        /// <summary>Minimizing hides the window in the tray; the X button still exits.</summary>
        void AddTray()
        {
            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("Open Venus Control", null, (s, e) => Open());
            menu.Items.Add("Exit", null, (s, e) => { if (Dirty) Open(); Window.Close(); });
            _tray = new System.Windows.Forms.NotifyIcon { Text = "Venus Control", ContextMenuStrip = menu };
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("venus.ico"))
                _tray.Icon = new System.Drawing.Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
            _tray.MouseClick += (s, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) Open(); };
            _tray.Visible = true;
            Window.StateChanged += (s, e) => { if (Window.WindowState == WindowState.Minimized) Window.Hide(); else _lastState = Window.WindowState; };
            Window.Closed += (s, e) => { _tray.Visible = false; _tray.Dispose(); };
        }

        public void Open()
        {
            Window.Show();
            if (Window.WindowState == WindowState.Minimized) Window.WindowState = _lastState;
            Window.Activate();
        }

        public void Start()
        {
            AddTray();

            Window.Deactivated += (s, e) => StopCapture();
            Window.Closing += (s, e) =>
            {
                if (_busy) { e.Cancel = true; return; }
                if (Dirty && !Ask("You have changes that are not saved to the mouse. Close anyway?")) e.Cancel = true;
            };
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            t.Tick += (s, e) => Poll();
            t.Start();
            Window.Loaded += (s, e) => Poll();
        }

        // ---------- connection and saving ----------

        async void Poll()
        {
            if (_busy) return;
            bool vendor = false;
            int active = -1, switches = _switches;
            bool here = await Task.Run(() =>
            {
                vendor = VendorRunning();
                if (Mouse.FindPath() == null) return false;
                try { active = Mouse.ReadActiveProfile(); } catch (Exception) { }   // unplugged or busy: try again next time
                return true;
            });
            // A profile picked here while this was reading makes the answer out of date.
            if ((!here || active >= 0) && !_switching && switches == _switches) ShowActive(active);
            F<Border>("Warn").Visibility = vendor ? Visibility.Visible : Visibility.Collapsed;
            if (_busy || here == _connected) return;
            _connected = here;
            F<Ellipse>("Dot").Fill = new SolidColorBrush(here ? Color.FromRgb(0x44, 0xD6, 0x2C) : Color.FromRgb(0xE5, 0x48, 0x3B));
            F<TextBlock>("Conn").Text = here ? "Venus connected" : "Mouse not connected";
            // Keep unsaved edits across an unplug; only load when there is nothing to lose.
            if (here && !Dirty) await Run("Reading the mouse...", ReadAll);
            else if (!here) ShowStatus("Plug the mouse in with its cable. Your edits here are kept.", true);
            Enable();
        }

        int _active = -1;

        /// <summary>Follows the mouse: the profile it is using is the one shown and edited here.</summary>
        public void ShowActive(int active)
        {
            _active = active;
            bool known = active >= 0 && active <= 4;
            if (known && _edit != null && active != _profile) ShowProfile(active);
            if (_tray != null) _tray.Text = "Venus Control\n" + (known ? "Active: " + ProfileTitle(active) : "Mouse not connected");
        }

        /// <summary>Shows a profile without touching the mouse. Unsaved edits in every profile are kept.</summary>
        void ShowProfile(int p)
        {
            if (F<TabControl>("Tabs").SelectedIndex != 3) StopCapture();   // macros are shared, so a recording can go on
            _profile = p;
            Cb("ProfileBox").SelectedIndex = p;
            RefreshProfile();
        }

        int _wanted = -1, _switches;
        bool _switching;

        /// <summary>Puts the mouse on a profile. Quick picks in a row end on the last one.</summary>
        async void SwitchMouse(int p)
        {
            _wanted = p; _switches++;
            if (_switching) return;
            _switching = true;
            try
            {
                while (_wanted >= 0)
                {
                    int w = _wanted; _wanted = -1;
                    await Task.Run(() => Mouse.SetActiveProfile(w));
                    if (_wanted < 0) ShowActive(w);
                }
            }
            catch (Exception ex) { ShowStatus("Could not switch the mouse to that profile: " + ex.Message, true); }
            _wanted = -1; _switching = false;
        }

        static bool VendorRunning()
        {
            foreach (var p in Process.GetProcessesByName("hid").Concat(Process.GetProcessesByName("ldcfg")))
                using (p)
                {
                    try { if (p.MainModule.FileName.IndexOf("utechsmart", StringComparison.OrdinalIgnoreCase) >= 0) return true; }
                    catch { return true; }
                }
            return false;
        }

        async Task Run(string message, Func<Task<string>> work)
        {
            if (_busy) return;
            _busy = true; Enable(); ShowStatus(message, false);
            try { ShowStatus(await work(), false); }
            catch (Exception ex) { ShowStatus(ex.Message, true); }
            _busy = false; Enable();
        }

        async Task<string> ReadAll()
        {
            int active = 0;
            bool firstLoad = _mouse == null;
            var img = await Task.Run(() => { active = Mouse.ReadActiveProfile(); return Mouse.ReadImage(); });
            LoadImage(img, firstLoad && active < 5 ? active : _profile);
            return "Loaded from the mouse.";
        }

        public void LoadImage(byte[] img, int profile)
        {
            _mouse = img; _edit = (byte[])img.Clone(); _profile = profile;
            Cb("ProfileBox").SelectedIndex = _profile;
            RefreshAll();
            Enable();
        }

        async Task<string> SaveAll()
        {
            var want = (byte[])_edit.Clone();
            string dir = System.IO.Path.Combine(_folder, "Backups");
            var after = await Task.Run(() =>
            {
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(System.IO.Path.Combine(dir, "auto-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss") + ".venus"), Mouse.ReadImage());
                return Mouse.Apply(want, false);
            });
            _mouse = after; _edit = (byte[])after.Clone();
            RefreshAll();
            return "Saved to the mouse and checked.";
        }

        string Problem()
        {
            for (int p = 0; p < 5; p++)
                if (!Enumerable.Range(0, 20).Any(i => _edit[Layout.Button(p, i)] == 0x81))
                    return ProfileTitle(p) + " has no button set to Left click. Set one before saving.";
            for (int m = 0; m < Layout.MacroCount; m++)
            {
                var stuck = Macros.Stuck(Macros.Read(_edit, m));
                if (stuck.Count > 0) return "Macro \"" + MacroTitle(m) + "\" never releases " + Keys.Name(stuck[0]) + ", so the key would stay down. Add a release step or record it again.";
            }
            return null;
        }

        bool Dirty { get { return _edit != null && Mouse.Diff(_mouse, _edit).Count > 0; } }

        void Changed()
        {
            if (_loading) return;
            RefreshLabels();
            ShowStatus(Dirty ? "You have unsaved changes." : "No unsaved changes.", false);
            Enable();
        }

        void ShowStatus(string text, bool error)
        {
            var s = F<TextBlock>("Status");
            s.Text = text;
            s.Foreground = new SolidColorBrush(error ? Color.FromRgb(0xFF, 0x7A, 0x6B) : Color.FromRgb(0xB4, 0xB4, 0xB4));
        }

        void Enable()
        {
            bool have = _edit != null, dirty = Dirty;
            F<TabControl>("Tabs").IsEnabled = have && !_busy;
            Cb("ProfileBox").IsEnabled = have && !_busy;
            F<Button>("Save").IsEnabled = F<Button>("MacroSave").IsEnabled = dirty && _connected && !_busy;
            Cb("MacroBox").IsEnabled = F<Button>("MacroMore").IsEnabled = F<Button>("MacroNew").IsEnabled = have && !_busy;
            F<Button>("Revert").IsEnabled = dirty && !_busy;
            F<Button>("Reload").IsEnabled = _connected && !_busy;

        }

        // ---------- building the window ----------

        void Build()
        {
            for (int i = 0; i < 5; i++)
            {
                Cb("ProfileBox").Items.Add(new Item(ProfileTitle(i), i));
            }
            F<Button>("ProfileRename").Click += (s, e) =>
            {
                string name = Prompt("Name for profile " + (_profile + 1), _profileNames[_profile] ?? "");
                if (name != null) RenameProfile(_profile, name);
            };
            Cb("ProfileBox").SelectionChanged += (s, e) =>
            {
                int p = Id(Cb("ProfileBox"));
                if (_edit == null || p < 0 || _profile == p) return;
                if (_connected) _active = p;
                ShowProfile(p);
                if (_connected) SwitchMouse(p);
            };
            BuildChrome();
            foreach (int i in Enumerable.Range(6, 12)) AddButton(i);
            foreach (int i in Layout.MainButtons) AddButton(i);

            BuildButtonEditor();
            BuildDpi();
            BuildLighting();
            BuildMacros();
            BuildBackups();

            F<Button>("Save").Click += async (s, e) =>
            {
                string bad = Problem();
                if (bad != null) { ShowStatus(bad, true); return; }
                await Run("Saving. Keep the mouse plugged in...", SaveAll);
            };
            F<Button>("Revert").Click += (s, e) => { StopCapture(); _edit = (byte[])_mouse.Clone(); RestoreNames(); RefreshAll(); Changed(); };
            F<Button>("Reload").Click += async (s, e) =>
            {
                if (Dirty && !Ask("Reloading discards your unsaved changes. Continue?")) return;
                await Run("Reading the mouse...", ReadAll);
            };
        }

        /// <summary>Tab strip, page pills and the window buttons.</summary>
        void BuildChrome()
        {
            var tabs = F<TabControl>("Tabs");
            var pages = new[] { "PillCustomize", "PillPerformance", "PillLighting", "NavMacro", "NavBackup" };
            for (int i = 0; i < pages.Length; i++) { int n = i; F<RadioButton>(pages[i]).Checked += (s, e) => tabs.SelectedIndex = n; }
            F<RadioButton>("NavMouse").Checked += (s, e) =>
            {
                for (int i = 0; i < 3; i++) if (F<RadioButton>(pages[i]).IsChecked == true) tabs.SelectedIndex = i;
            };
            tabs.SelectionChanged += (s, e) =>
            {
                if (e.OriginalSource != tabs) return;
                StopCapture();
                int i = tabs.SelectedIndex;
                F<RadioButton>(i < 3 ? "NavMouse" : pages[i]).IsChecked = true;
                if (i < 3) F<RadioButton>(pages[i]).IsChecked = true;
                F<StackPanel>("Pills").Visibility = i < 3 ? Visibility.Visible : Visibility.Hidden;
                // Macros are shared by every profile, so the profile picker only shows where it applies.
                F<StackPanel>("ProfileArea").Visibility = i == 3 ? Visibility.Hidden : Visibility.Visible;
                F<StackPanel>("MacroArea").Visibility = F<RadioButton>("PillMacros").Visibility = i == 3 ? Visibility.Visible : Visibility.Collapsed;
                F<Button>("Save").Visibility = i == 3 ? Visibility.Collapsed : Visibility.Visible;   // the macro page has its own
                F<TextBlock>("PageTitle").Text = i < 3 ? "UTECHSMART VENUS" : i == 3 ? "MACRO" : "BACKUPS";
            };
            // The tab headers are hidden, so WPF never picks a first page by itself.
            tabs.SelectedIndex = 0;
            F<Button>("WinMin").Click += (s, e) => Window.WindowState = WindowState.Minimized;
            F<Button>("WinMax").Click += (s, e) => Window.WindowState = Window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            F<Button>("WinClose").Click += (s, e) => Window.Close();
            Window.StateChanged += (s, e) =>
            {
                bool max = Window.WindowState == WindowState.Maximized;
                // A maximized borderless window hangs over the screen edge by its resize border.
                F<Border>("Frame").Padding = max ? new Thickness(7) : new Thickness(0);
                F<Button>("WinMax").Content = max ? "\uE923" : "\uE922";
            };
        }

        readonly string[] _profileNames = new string[5];
        string ProfileNamesFile { get { return System.IO.Path.Combine(_folder, "profile-names.txt"); } }
        string ProfileTitle(int i) { return string.IsNullOrWhiteSpace(_profileNames[i]) ? "Profile " + (i + 1) : _profileNames[i]; }

        void LoadProfileNames()
        {
            try { if (File.Exists(ProfileNamesFile)) { var l = File.ReadAllLines(ProfileNamesFile, Encoding.UTF8); for (int i = 0; i < 5 && i < l.Length; i++) _profileNames[i] = l[i]; } }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Names live on this PC, not on the mouse. An empty name goes back to "Profile N".</summary>
        public void RenameProfile(int profile, string name)
        {
            _profileNames[profile] = name.Trim();
            foreach (var box in new[] { Cb("ProfileBox"), Cb("CopyTo") })
            {
                int sel = box.SelectedIndex;
                box.Items.Clear();
                for (int i = 0; i < 5; i++) box.Items.Add(new Item(ProfileTitle(i), i));
                box.SelectedIndex = sel;
            }
            if (_edit != null) RefreshAll();
            try { Directory.CreateDirectory(_folder); File.WriteAllLines(ProfileNamesFile, _profileNames.Select(n => n ?? ""), Encoding.UTF8); }
            catch (Exception ex) { ShowStatus("Could not save the profile name: " + ex.Message, true); }
        }

        bool Ask(string q) { return Dialog(q, null, "Yes", "No") != null; }
        string Prompt(string q, string value) { return Dialog(q, new TextBox { Text = value, MaxLength = 30, Width = 300, Margin = new Thickness(0, 14, 0, 0) }, "Save", "Cancel"); }

        /// <summary>Returns null when cancelled, otherwise the text typed (or "" without a text box).</summary>
        string Dialog(string q, TextBox input, string ok, string cancel)
        {
            var d = new Window
            {
                Owner = Window.IsVisible ? Window : null, WindowStartupLocation = WindowStartupLocation.CenterOwner, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight, ShowInTaskbar = false, Title = "Venus Control", Resources = Window.Resources,
                Background = new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11)), Foreground = Window.Foreground, FontFamily = Window.FontFamily, FontSize = 13,
                BorderBrush = (Brush)Window.FindResource("Accent"), BorderThickness = new Thickness(1)
            };
            var yes = new Button { Content = ok, IsDefault = true, MinWidth = 90, Style = (Style)Window.FindResource("Primary") };
            var no = new Button { Content = cancel, IsCancel = true, MinWidth = 90, Margin = new Thickness(0) };
            yes.Click += (s, e) => d.DialogResult = true;
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
            row.Children.Add(yes); row.Children.Add(no);
            var body = new StackPanel { Margin = new Thickness(26), MaxWidth = 420 };
            body.Children.Add(new TextBlock { Text = q, TextWrapping = TextWrapping.Wrap });
            if (input != null) { body.Children.Add(input); d.Loaded += (s, e) => { input.Focus(); input.SelectAll(); }; }
            body.Children.Add(row);
            d.Content = body;
            return d.ShowDialog() != true ? null : input == null ? "" : input.Text;
        }

        // Where each top button's label sits, and the point on the drawing it refers to.
        static readonly Dictionary<int, double[]> Callouts = new Dictionary<int, double[]>
        {
            { 0, new double[] { 0, 78, 219, 108 } }, { 3, new double[] { 0, 158, 181, 140 } }, { 19, new double[] { 0, 330, -1, 0 } },
            { 1, new double[] { 405, 62, 319, 104 } }, { 2, new double[] { 405, 132, 267, 130 } },
            { 4, new double[] { 405, 202, 269, 194 } }, { 5, new double[] { 405, 272, 269, 219 } }
        };
        readonly Dictionary<int, Shape[]> _marks = new Dictionary<int, Shape[]>();

        void AddButton(int index)
        {
            var action = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxHeight = 34, FontSize = 14, LineHeight = 17, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextTrimming = TextTrimming.CharacterEllipsis };
            bool side = index >= 6 && index <= 17;
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = side ? (index - 5).ToString() : Layout.ButtonName(index), FontSize = 13, FontWeight = FontWeights.Medium, Foreground = (Brush)Window.FindResource("Accent") });
            panel.Children.Add(action);
            var r = new RadioButton { Content = panel, GroupName = "b", Style = (Style)Window.FindResource("Pick"), IsChecked = index == _button };
            System.Windows.Automation.AutomationProperties.SetName(r, Layout.ButtonName(index));
            _labels[index] = action;
            r.Checked += (s, e) => { StopCapture(); _button = index; MarkSelected(); RefreshButton(); };
            if (side) { F<System.Windows.Controls.Primitives.UniformGrid>("SideGrid").Children.Add(r); return; }

            var c = Callouts[index]; var canvas = F<Canvas>("TopCanvas");
            r.Width = 132; r.Height = 60; r.Margin = new Thickness(0);
            Canvas.SetLeft(r, c[0]); Canvas.SetTop(r, c[1]);
            if (c[2] >= 0)
            {
                double x = c[0] == 0 ? 132 : c[0];
                var line = new Line { X1 = x, Y1 = c[1] + 30, X2 = c[2], Y2 = c[3], StrokeThickness = 1, IsHitTestVisible = false };
                var dot = new Ellipse { Width = 9, Height = 9, IsHitTestVisible = false };
                Canvas.SetLeft(dot, c[2] - 4.5); Canvas.SetTop(dot, c[3] - 4.5);
                canvas.Children.Add(line); canvas.Children.Add(dot);
                _marks[index] = new Shape[] { line, dot };
            }
            canvas.Children.Add(r);
            MarkSelected();
        }

        void MarkSelected()
        {
            foreach (var m in _marks)
            {
                var b = m.Key == _button ? (Brush)Window.FindResource("Accent") : new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A));
                m.Value[0].Stroke = b; m.Value[1].Fill = b;
            }
        }
        static void Select(ComboBox c, int id) { c.SelectedItem = c.Items.Cast<Item>().FirstOrDefault(i => i.Id == id); }
        static int Id(ComboBox c) { return c.SelectedItem == null ? -1 : ((Item)c.SelectedItem).Id; }
        static bool Num(string s, int min, int max, out int v) { return int.TryParse(s.Trim(), out v) && v >= min && v <= max; }

        /// <summary>Marks a number box red while its text is out of range; the last good value is kept.</summary>
        void NumberBox(string name, int min, int max, Action<int> set)
        {
            var t = Tb(name);
            t.TextChanged += (s, e) =>
            {
                int v; bool ok = Num(t.Text, min, max, out v);
                t.BorderBrush = ok ? (Brush)Window.FindResource("Line") : Brushes.OrangeRed;
                t.ToolTip = ok ? null : string.Format("Enter a whole number from {0} to {1}.", min, max);
                if (ok && !_loading) set(v);
            };
        }

        // ---------- buttons ----------

        byte[] Code
        {
            get { return _edit.Skip(Layout.Button(_profile, _button)).Take(4).ToArray(); }
            set { Array.Copy(value, 0, _edit, Layout.Button(_profile, _button), 4); Changed(); }
        }

        void BuildButtonEditor()
        {
            var kind = Cb("Kind");
            kind.Items.Add(new Item("Keyboard key or shortcut", KindKey));
            kind.Items.Add(new Item("Macro", KindMacro));
            kind.Items.Add(new Item("Rapid fire", KindFire));
            for (int i = 0; i < Actions.All.Length; i++) kind.Items.Add(new Item(Actions.All[i].Name, i));
            kind.SelectionChanged += (s, e) =>
            {
                if (_loading || kind.SelectedItem == null) return;
                StopCapture();
                int k = Id(kind);
                if (k == KindKey) Code = Actions.Key(0, 0x04);
                else if (k == KindMacro) Code = Actions.Macro(0, 0, 1);
                else if (k == KindFire) Code = new byte[] { 0x99, 0x81, 3, 0 };
                else if (k < Actions.All.Length) Code = Actions.All[k].Code;
                RefreshButton();
            };

            Cb("KeyList").Items.Add(new Item("(modifiers only)", 0));
            foreach (int u in Keys.Usages) if (u < 0xE0) Cb("KeyList").Items.Add(new Item(Keys.Name(u), u));
            Cb("KeyList").SelectionChanged += (s, e) => KeyEdited();
            foreach (var n in new[] { "ModCtrl", "ModShift", "ModAlt", "ModWin" }) F<CheckBox>(n).Click += (s, e) => KeyEdited();
            F<Button>("KeyCapture").Click += (s, e) =>
            {
                if (_capture != null) { StopCapture(); return; }
                int mods = 0;
                F<Button>("KeyCapture").Content = "Press the keys now...";
                _capture = (u, down) =>
                {
                    if (u >= 0xE0) { int bit = 1 << ((u - 0xE0) & 3); mods = down ? mods | bit : mods & ~bit; return; }
                    if (!down) return;
                    StopCapture();
                    Code = Actions.Key(mods, u);
                    RefreshButton();
                };
            };

            Cb("MacroMode").Items.Add(new Item("Run a set number of times", 0));
            Cb("MacroMode").Items.Add(new Item("Repeat while held", 1));
            Cb("MacroMode").Items.Add(new Item("Repeat until pressed again", 2));
            Cb("MacroMode").SelectionChanged += (s, e) => MacroEdited();
            Cb("MacroPick").SelectionChanged += (s, e) => MacroEdited();
            NumberBox("MacroTimes", 1, 255, v => MacroEdited());

            foreach (var i in new[] { new Item("Left click", 0x81), new Item("Right click", 0x82), new Item("Middle click", 0x83) }) Cb("FireKey").Items.Add(i);
            foreach (int u in Keys.Usages) if (u < 0x80) Cb("FireKey").Items.Add(new Item(Keys.Name(u), u));
            Cb("FireKey").SelectionChanged += (s, e) => { if (!_loading && Id(Cb("FireKey")) >= 0) { var c = Code; c[1] = (byte)Id(Cb("FireKey")); Code = c; } };
            NumberBox("FireTimes", 1, 255, v => { var c = Code; c[2] = (byte)v; Code = c; });
            NumberBox("FireDelay", 0, 2550, v => { var c = Code; c[3] = (byte)(v / 10); Code = c; });
        }

        void KeyEdited()
        {
            if (_loading) return;
            int mods = (F<CheckBox>("ModCtrl").IsChecked == true ? 1 : 0) | (F<CheckBox>("ModShift").IsChecked == true ? 2 : 0) | (F<CheckBox>("ModAlt").IsChecked == true ? 4 : 0) | (F<CheckBox>("ModWin").IsChecked == true ? 8 : 0);
            Code = Actions.Key(mods, Math.Max(0, Id(Cb("KeyList"))));
        }

        void MacroEdited()
        {
            if (_loading || Id(Cb("MacroPick")) < 0) return;
            int n, mode = Id(Cb("MacroMode"));
            F<StackPanel>("CountPanel").Visibility = mode == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!Num(Tb("MacroTimes").Text, 1, 255, out n)) n = 1;
            Code = Actions.Macro(Id(Cb("MacroPick")), mode, n);
        }

        void RefreshLabels()
        {
            foreach (var kv in _labels)
            {
                string d = Actions.Describe(_edit.Skip(Layout.Button(_profile, kv.Key)).Take(4).ToArray(), MacroTitle);
                kv.Value.Text = d.StartsWith("Macro: ") ? d.Substring(7) : d; kv.Value.ToolTip = d;
            }
        }

        void RefreshButton()
        {
            if (_edit == null) return;
            _loading = true;
            var c = Code2();
            F<TextBlock>("BtnTitle").Text = Layout.ButtonName(_button);
            var kind = Cb("Kind");
            var other = kind.Items.Cast<Item>().FirstOrDefault(i => i.Id == KindOther);
            if (other != null) kind.Items.Remove(other);
            var f = Actions.FindFixed(c);
            int k = f != null ? Array.IndexOf(Actions.All, f) : Actions.IsKey(c) ? KindKey : Actions.IsMacro(c) ? KindMacro : Actions.IsFire(c) ? KindFire : KindOther;
            if (k == KindOther) kind.Items.Add(new Item(Actions.Describe(c, MacroTitle), KindOther));
            Select(kind, k);
            F<StackPanel>("KeyPanel").Visibility = k == KindKey ? Visibility.Visible : Visibility.Collapsed;
            F<StackPanel>("MacroPanel").Visibility = k == KindMacro ? Visibility.Visible : Visibility.Collapsed;
            F<StackPanel>("FirePanel").Visibility = k == KindFire ? Visibility.Visible : Visibility.Collapsed;
            if (k == KindKey)
            {
                Select(Cb("KeyList"), c[2]);
                F<CheckBox>("ModCtrl").IsChecked = (c[1] & 1) != 0; F<CheckBox>("ModShift").IsChecked = (c[1] & 2) != 0;
                F<CheckBox>("ModAlt").IsChecked = (c[1] & 4) != 0; F<CheckBox>("ModWin").IsChecked = (c[1] & 8) != 0;
            }
            if (k == KindMacro)
            {
                Cb("MacroPick").Items.Clear();
                for (int i = 0; i < Layout.MacroCount; i++) Cb("MacroPick").Items.Add(new Item(MacroTitle(i), i));
                Select(Cb("MacroPick"), c[1] & 0x3F);
                int mode = (c[1] & 0x80) != 0 ? 1 : (c[1] & 0x40) != 0 ? 2 : 0;
                Select(Cb("MacroMode"), mode);
                Tb("MacroTimes").Text = (mode == 0 ? Math.Max(1, c[2] + 256 * c[3]) : 1).ToString();
                F<StackPanel>("CountPanel").Visibility = mode == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            if (k == KindFire) { Select(Cb("FireKey"), c[1]); Tb("FireTimes").Text = c[2].ToString(); Tb("FireDelay").Text = (c[3] * 10).ToString(); }
            _loading = false;
        }
        byte[] Code2() { return Code; }

        // ---------- DPI, polling ----------

        void BuildDpi()
        {
            var count = Cb("StageCount");
            for (int i = 2; i <= 5; i++) count.Items.Add(new Item(i.ToString(), i));
            count.SelectionChanged += (s, e) =>
            {
                if (_loading) return;
                int b = Layout.Base[_profile];
                _edit[b] = (byte)Id(count);
                if (_edit[b + 2] >= _edit[b]) _edit[b + 2] = 1;
                RefreshDpi(); Changed();
            };
            for (int i = 0; i < 5; i++)
            {
                int n = i;
                var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
                var name = new TextBlock { Text = "Stage " + (i + 1), Width = 70, VerticalAlignment = VerticalAlignment.Center };
                _stageText[i] = new TextBlock { Width = 100, TextAlignment = TextAlignment.Right, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
                _stage[i] = new Slider { Minimum = Dpi.Min, Maximum = Dpi.Max, IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1, LargeChange = 5, Width = 380, VerticalAlignment = VerticalAlignment.Center };
                System.Windows.Automation.AutomationProperties.SetName(_stage[i], "DPI stage " + (i + 1));
                _stage[i].ValueChanged += (s, e) =>
                {
                    if (_loading) return;
                    int step = (int)Math.Round(_stage[n].Value);
                    var enc = Dpi.Encode(step);
                    int o = Layout.Stage(_profile, n);
                    _edit[o] = 1; _edit[o + 1] = enc[0]; _edit[o + 2] = enc[1];
                    _stageText[n].Text = Dpi.Value(step) + " DPI";
                    Changed();
                };
                row.Children.Add(name); row.Children.Add(_stage[i]); row.Children.Add(_stageText[i]);
                F<StackPanel>("Stages").Children.Add(row);
            }
            foreach (int hz in Mouse.PollingRates) Cb("Polling").Items.Add(new Item(hz + " Hz", hz));
            Cb("Polling").SelectionChanged += (s, e) =>
            {
                if (_loading || Id(Cb("Polling")) < 0) return;
                _edit[Mouse.PollingAddress(_profile)] = Mouse.PollingCode(Id(Cb("Polling")));
                Changed();
            };
        }

        void RefreshDpi()
        {
            _loading = true;
            int count = _edit[Layout.Base[_profile]];
            Select(Cb("StageCount"), count);
            int ms = _edit[Mouse.PollingAddress(_profile)];
            Select(Cb("Polling"), ms == 0 ? -1 : 1000 / ms);
            for (int i = 0; i < 5; i++)
            {
                int o = Layout.Stage(_profile, i), step = Dpi.Decode(_edit[o + 1], _edit[o + 2]);
                ((DockPanel)F<StackPanel>("Stages").Children[i]).Visibility = i < count ? Visibility.Visible : Visibility.Collapsed;
                _stage[i].Value = Math.Max(Dpi.Min, step);
                _stageText[i].Text = step < 0 ? "Unknown" : Dpi.Value(step) + " DPI";
            }
            _loading = false;
        }

        // ---------- lighting ----------

        void BuildLighting()
        {
            for (int i = 0; i < EffectNames.Length; i++) Cb("Effect").Items.Add(new Item(EffectNames[i], i));
            foreach (var hex in new[] { "FF0000", "FF7A00", "FFFF00", "00FF00", "00FFFF", "0000FF", "FF00FF", "FFFFFF" })
            {
                string h = hex;
                var b = new Button { Width = 34, Height = 28, Margin = new Thickness(0, 0, 8, 0), Background = (Brush)new BrushConverter().ConvertFromString("#" + h), ToolTip = "#" + h };
                System.Windows.Automation.AutomationProperties.SetName(b, "Color #" + h);
                b.Click += (s, e) => Tb("Hex").Text = "#" + h;
                F<WrapPanel>("Presets").Children.Add(b);
            }
            Cb("Effect").SelectionChanged += (s, e) =>
            {
                if (_loading) return;
                int o = Layout.Light(_profile); var c = EffectCodes[Id(Cb("Effect"))];
                _edit[o] = 0x80; _edit[o + 4] = (byte)c[0]; _edit[o + 6] = (byte)c[1];
                _edit[o + 5] = (byte)(c[0] < 2 ? 0 : _edit[o + 5] == 0 ? 5 : Math.Min((int)_edit[o + 5], c[0] == 4 ? 8 : 9));
                RefreshLight(); Changed();
            };
            F<Slider>("Bright").ValueChanged += (s, e) => { if (!_loading) { _edit[Layout.Light(_profile) + 7] = (byte)F<Slider>("Bright").Value; Changed(); } };
            F<Slider>("Speed").ValueChanged += (s, e) => { if (!_loading) { _edit[Layout.Light(_profile) + 5] = (byte)F<Slider>("Speed").Value; Changed(); } };
            foreach (var n in new[] { "R", "G", "B" })
                F<Slider>(n).ValueChanged += (s, e) => { if (!_loading) SetColor((byte)F<Slider>("R").Value, (byte)F<Slider>("G").Value, (byte)F<Slider>("B").Value); };
            Tb("Hex").TextChanged += (s, e) =>
            {
                if (_loading) return;
                string h = Tb("Hex").Text.Trim().TrimStart('#'); int v;
                if (h.Length == 6 && int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out v)) SetColor((byte)(v >> 16), (byte)(v >> 8), (byte)v);
            };
        }

        void SetColor(byte r, byte g, byte b)
        {
            int o = Layout.Light(_profile);
            _edit[o + 1] = r; _edit[o + 2] = g; _edit[o + 3] = b;
            RefreshLight(); Changed();
        }

        void RefreshLight()
        {
            bool was = _loading; _loading = true;
            int o = Layout.Light(_profile);
            byte r = _edit[o + 1], g = _edit[o + 2], b = _edit[o + 3];
            Cb("Effect").SelectedIndex = Array.FindIndex(EffectCodes, c => c[0] == _edit[o + 4] && (c[0] == 0 || c[1] == _edit[o + 6]));
            F<Slider>("Bright").Value = _edit[o + 7];
            F<Slider>("R").Value = r; F<Slider>("G").Value = g; F<Slider>("B").Value = b;
            F<Border>("Swatch").Background = new SolidColorBrush(Color.FromRgb(r, g, b));
            string hex = string.Format("#{0:X2}{1:X2}{2:X2}", r, g, b);
            if (!Tb("Hex").IsKeyboardFocused) Tb("Hex").Text = hex;
            bool speed = _edit[o + 4] >= 2;
            F<StackPanel>("SpeedPanel").Visibility = speed ? Visibility.Visible : Visibility.Collapsed;
            F<Slider>("Speed").Maximum = _edit[o + 4] == 4 ? 8 : 9;
            F<Slider>("Speed").Value = Math.Max(1, (int)_edit[o + 5]);
            F<TextBlock>("SpeedLabel").Text = "Speed setting";
            _loading = was;
        }

        // ---------- macros ----------

        string NamesFile { get { return System.IO.Path.Combine(_folder, "macro-names.txt"); } }

        void LoadNames()
        {
            try
            {
                if (File.Exists(NamesFile)) { var l = File.ReadAllLines(NamesFile, Encoding.UTF8); for (int i = 0; i < _names.Length && i < l.Length; i++) _names[i] = l[i]; return; }
                // First run: pick up the names used by the vendor software. Slot numbers are the same.
                string v = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"UtechSmart Venus Gaming Mouse\MacroDB\MacroSet.MSDB");
                if (!File.Exists(v)) return;
                foreach (var line in File.ReadAllLines(v))
                {
                    if (line.StartsWith("[Setting")) break;
                    int eq = line.IndexOf('='), n;
                    if (eq > 0 && int.TryParse(line.Substring(0, eq), out n) && n >= 0 && n < _names.Length) _names[n] = line.Substring(eq + 1).Trim();
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void SaveNames()
        {
            try { Directory.CreateDirectory(_folder); File.WriteAllLines(NamesFile, _names.Select(n => n ?? ""), Encoding.UTF8); }
            catch (Exception ex) { ShowStatus("Could not save macro names: " + ex.Message, true); }
        }

        string MacroTitle(int i) { return i < _names.Length && !string.IsNullOrWhiteSpace(_names[i]) ? _names[i] : "Macro " + (i + 1); }

        List<Step> Steps { get { return Macros.Read(_edit, _slot); } }

        // ---------- key capture ----------

        void OnMessage(ref MSG m, ref bool handled)
        {
            if (_capture == null) return;
            bool down = m.message == 0x100 || m.message == 0x104, up = m.message == 0x101 || m.message == 0x105;
            if (!down && !up) return;
            handled = true;
            long lp = m.lParam.ToInt64();
            if (down && (lp & 0x40000000) != 0) return;   // auto-repeat
            int u = Keys.FromMessage(lp);
            if (u != 0) _capture(u, down);
        }

        void StopCapture()
        {
            if (_capture == null) return;
            _capture = null;
            if (_finish != null) { var f = _finish; _finish = null; f(); }
            F<Button>("KeyCapture").Content = "Click, then press the keys";
            F<TextBlock>("RecordText").Text = "RECORD";
            F<TextBlock>("AddKeyText").Text = "KEYBOARD FUNCTION";
            ShowStatus(Dirty ? "You have unsaved changes." : "No unsaved changes.", false);
        }

        // ---------- backups ----------

        void BuildBackups()
        {
            for (int i = 0; i < 5; i++) Cb("CopyTo").Items.Add(new Item(ProfileTitle(i), i));
            const string filter = "Venus backup (*.venus)|*.venus";
            string dir = System.IO.Path.Combine(_folder, "Backups");
            F<Button>("BackupSave").Click += (s, e) =>
            {
                Directory.CreateDirectory(dir);
                var d = new Microsoft.Win32.SaveFileDialog { Filter = filter, InitialDirectory = dir, FileName = "venus-" + DateTime.Now.ToString("yyyy-MM-dd") + ".venus" };
                if (d.ShowDialog(Window) == true) { File.WriteAllBytes(d.FileName, _mouse); ShowStatus("Backup saved. It holds what is on the mouse now, not unsaved changes.", false); }
            };
            F<Button>("BackupLoad").Click += (s, e) =>
            {
                Directory.CreateDirectory(dir);
                var d = new Microsoft.Win32.OpenFileDialog { Filter = filter, InitialDirectory = dir };
                if (d.ShowDialog(Window) != true) return;
                var b = File.ReadAllBytes(d.FileName);
                if (!ValidBackup(b)) { ShowStatus("That file is not a Venus backup.", true); return; }
                _edit = b; RefreshAll(); Changed();
            };
            F<Button>("BackupOpen").Click += (s, e) => { Directory.CreateDirectory(dir); Process.Start(dir); };
            F<Button>("CopyGo").Click += (s, e) =>
            {
                int to = Id(Cb("CopyTo"));
                if (to < 0 || to == _profile) { ShowStatus("Choose a different profile to copy to.", true); return; }
                Array.Copy(_edit, Layout.Base[_profile], _edit, Layout.Base[to], 0x92);
                Array.Copy(_edit, Layout.Light(_profile), _edit, Layout.Light(to), 8);
                Array.Copy(_edit, Mouse.PollingAddress(_profile), _edit, Mouse.PollingAddress(to), 2);
                Changed();
                ShowStatus("Copied to " + ProfileTitle(to) + ". Save to put it on the mouse.", false);
            };
        }

        public static bool ValidBackup(byte[] b)
        {
            return b.Length == Mouse.ImageSize && Layout.Base.All(o => b[o] >= 1 && b[o] <= 8 && b[o + 0x40] == 0x14 && b[o + 0x41] == 0);
        }

        void RefreshAll()
        {
            ShowActive(_active); RefreshProfile(); ClearUndo(); RefreshMacroList(); RefreshSteps();
        }

        void RefreshProfile()
        {
            RefreshLabels(); RefreshButton(); RefreshDpi(); RefreshLight();
            F<TextBlock>("CopyInfo").Text = "Copies the buttons, DPI, polling rate and lighting of " + ProfileTitle(_profile) + " to:";
        }
    }
}
