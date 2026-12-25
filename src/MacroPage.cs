using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace VenusControl
{
    /// <summary>The macro page: picker, ADD panel, step list, recording, undo and step properties.</summary>
    public partial class Ui
    {
        readonly Stack<List<Step>> _undo = new Stack<List<Step>>(), _redo = new Stack<List<Step>>();
        readonly string[] _deleted = new string[Layout.MacroCount];
        Action _finish;

        void ClearUndo() { _undo.Clear(); _redo.Clear(); }

        /// <summary>Changes the open macro. Pass undo = false for a change that belongs to one already recorded.</summary>
        bool SetSteps(List<Step> s, IEnumerable<int> select, bool undo = true)
        {
            if (s.Count > Layout.MacroEvents) { ShowStatus("That does not fit. A macro can hold at most " + Layout.MacroEvents + " steps, and this would need " + s.Count + ".", true); return false; }
            if (undo) { _undo.Push(Steps); _redo.Clear(); }
            Macros.Write(_edit, _slot, s);
            RefreshSteps();
            var l = F<ListBox>("StepList");
            if (select != null) foreach (int i in select) if (i >= 0 && i < s.Count) { l.SelectedItems.Add(l.Items[i]); l.ScrollIntoView(l.Items[i]); }
            Changed();
            return true;
        }

        void Rewind(Stack<List<Step>> from, Stack<List<Step>> to)
        {
            StopCapture();
            if (from.Count == 0) return;
            to.Push(Steps);
            SetSteps(from.Pop(), null, false);
        }

        List<int> SelectedSteps()
        {
            var l = F<ListBox>("StepList");
            return l.SelectedItems.Cast<object>().Select(o => l.Items.IndexOf(o)).OrderBy(i => i).ToList();
        }

        void BuildMacros()
        {
            Cb("MacroBox").SelectionChanged += (s, e) => { if (!_loading && Id(Cb("MacroBox")) >= 0) OpenMacro(Id(Cb("MacroBox"))); };
            F<Button>("MacroNew").Click += (s, e) =>
            {
                StopCapture();
                if (FreeSlot() < 0) { NoRoom(); return; }
                string name = Prompt("Name for the new macro", "Macro " + (FreeSlot() + 1));
                if (name != null) NewMacro(name);
            };
            F<Button>("MacroMore").Click += (s, e) => ShowMenu("MacroMore", new[] { "Rename", "Duplicate", "Delete" }, i =>
            {
                StopCapture();
                if (i == 0) { string n = Prompt("Macro name", MacroTitle(_slot)); if (n != null) { _names[_slot] = n.Trim(); NamesChanged(); } }
                if (i == 1) { var st = Steps; if (NewMacro(MacroTitle(_slot) + " copy")) SetSteps(st, null); }
                if (i == 2 && Ask("Delete \"" + MacroTitle(_slot) + "\"?" + (UsedBy(_slot).Count == 0 ? "" : " These buttons use it and will do nothing: " + string.Join(", ", UsedBy(_slot)) + "."))) DeleteMacro();
            });

            F<Button>("Record").Click += (s, e) => { if (_capture != null) StopCapture(); else StartRecording(); };
            F<Button>("RecordMore").Click += (s, e) => F<Popup>("RecordMenu").IsOpen = true;
            F<Button>("DelayAll").Click += (s, e) =>
            {
                int ms; if (!ReadDelay(Tb("FixedDelay"), out ms)) return;
                StopCapture(); SetSteps(Steps.Select(x => x.IsDelay ? Step.Delay(ms) : x).ToList(), null);
            };
            F<Button>("Undo").Click += (s, e) => Rewind(_undo, _redo);
            F<Button>("Redo").Click += (s, e) => Rewind(_redo, _undo);
            F<Button>("MacroSave").Click += (s, e) => { StopCapture(); F<Button>("Save").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); };

            F<Button>("AddDelay").Click += (s, e) => { StopCapture(); Insert(new List<Step> { Step.Delay(100) }, false); };
            F<Button>("AddKey").Click += (s, e) =>
            {
                if (_capture != null) { StopCapture(); return; }
                F<TextBlock>("AddKeyText").Text = "PRESS A KEY NOW...";
                _capture = (u, down) => { if (!down) return; StopCapture(); Insert(Spaced(new List<Step> { Step.Down(u), Step.Up(u) }), true); };
            };
            F<Button>("AddMacro").Click += (s, e) =>
            {
                StopCapture();
                var from = Enumerable.Range(0, Layout.MacroCount).Where(i => i != _slot && Macros.Read(_edit, i).Count > 0).ToList();
                if (from.Count == 0) { ShowStatus("There is no other macro to add.", true); return; }
                ShowMenu("AddMacro", from.Select(i => MacroTitle(i)).ToArray(), i => Insert(Macros.Read(_edit, from[i]), true));
            };
            F<Button>("AddText").Click += (s, e) =>
            {
                StopCapture();
                string text = Prompt("Text to type", ""); if (string.IsNullOrEmpty(text)) return;
                char bad; var st = Keys.Type(text, out bad);
                if (st == null) ShowStatus("Your keyboard has no single key for \"" + bad + "\", so the mouse cannot type it.", true); else Insert(Spaced(st), true);
            };

            var list = F<ListBox>("StepList");
            list.SelectionChanged += (s, e) => RefreshProps();
            list.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Delete) { DeleteSteps(); e.Handled = true; } };
            F<CheckBox>("PickAll").Click += (s, e) => { if (F<CheckBox>("PickAll").IsChecked == true) list.SelectAll(); else list.UnselectAll(); };
            F<Button>("StepDel").Click += (s, e) => DeleteSteps();
            F<Button>("StepUp").Click += (s, e) => Move(-1);
            F<Button>("StepDown").Click += (s, e) => Move(1);
            foreach (int u in Keys.Usages) Cb("StepKey").Items.Add(new Item(Keys.Name(u), u));
            Cb("StepAction").Items.Add(new Item("Press", 0x84)); Cb("StepAction").Items.Add(new Item("Release", 0x04));
            Cb("StepKey").SelectionChanged += (s, e) => KeyStepEdited();
            Cb("StepAction").SelectionChanged += (s, e) => KeyStepEdited();
            Tb("StepDelay").LostFocus += (s, e) => DelayEdited();
            Tb("StepDelay").KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) { DelayEdited(); e.Handled = true; } };
        }

        void ShowMenu(string button, string[] items, Action<int> pick)
        {
            var b = F<Button>(button);
            var m = new ContextMenu { PlacementTarget = b, Placement = PlacementMode.Bottom, Style = (Style)Window.FindResource(typeof(ContextMenu)) };
            for (int i = 0; i < items.Length; i++)
            {
                int n = i; var it = new MenuItem { Header = new TextBlock { Text = items[i] }, Style = (Style)Window.FindResource(typeof(MenuItem)) };
                it.Click += (s, e) => pick(n);
                m.Items.Add(it);
            }
            b.ContextMenu = m; m.Closed += (s, e) => b.ContextMenu = null; m.IsOpen = true;
        }

        // ---------- the list of macros ----------

        void OpenMacro(int slot) { StopCapture(); _slot = slot; ClearUndo(); RefreshMacroList(); RefreshSteps(); }
        void NamesChanged() { SaveNames(); RefreshMacroList(); RefreshLabels(); RefreshButton(); RefreshSteps(); }
        void NoRoom() { ShowStatus("The mouse holds " + Layout.MacroCount + " macros and all are in use. Delete one first.", true); }

        /// <summary>A slot with no steps, no name and no button pointing at it, or -1.</summary>
        int FreeSlot()
        {
            for (int i = 0; i < Layout.MacroCount; i++) if (string.IsNullOrWhiteSpace(_names[i]) && Macros.Read(_edit, i).Count == 0 && UsedBy(i).Count == 0) return i;
            return -1;
        }

        public bool NewMacro(string name)
        {
            int slot = FreeSlot();
            if (slot < 0) { NoRoom(); return false; }
            _names[slot] = string.IsNullOrWhiteSpace(name) ? "Macro " + (slot + 1) : name.Trim();
            OpenMacro(slot); NamesChanged();
            return true;
        }

        public void DeleteMacro()
        {
            _deleted[_slot] = _names[_slot]; _names[_slot] = "";
            if (Steps.Count > 0) SetSteps(new List<Step>(), null);
            OpenMacro(Enumerable.Range(0, Layout.MacroCount).FirstOrDefault(i => Macros.Read(_edit, i).Count > 0));
            NamesChanged();
        }

        /// <summary>After "Discard changes" brings a deleted macro back, give it its name again.</summary>
        void RestoreNames()
        {
            bool any = false;
            for (int i = 0; i < Layout.MacroCount; i++)
                if (_deleted[i] != null && string.IsNullOrWhiteSpace(_names[i]) && Macros.Read(_edit, i).Count > 0) { _names[i] = _deleted[i]; _deleted[i] = null; any = true; }
            if (any) SaveNames();
        }

        void RefreshMacroList()
        {
            bool was = _loading; _loading = true;
            var l = Cb("MacroBox"); l.Items.Clear();
            for (int i = 0; i < Layout.MacroCount; i++)
                if (i == _slot || !string.IsNullOrWhiteSpace(_names[i]) || Macros.Read(_edit, i).Count > 0) l.Items.Add(new Item(MacroTitle(i), i));
            Select(l, _slot);
            _loading = was;
        }

        List<string> UsedBy(int slot)
        {
            var used = new List<string>();
            for (int p = 0; p < 5; p++) for (int i = 0; i < 20; i++)
                { int o = Layout.Button(p, i); if (_edit[o] == 0x91 && (_edit[o + 1] & 0x3F) == slot) used.Add(ProfileTitle(p) + " " + Layout.ButtonName(i)); }
            return used;
        }

        // ---------- editing steps ----------

        /// <summary>Reads a delay typed in seconds, with a comma or a dot.</summary>
        bool ReadDelay(TextBox t, out int ms)
        {
            double v; ms = 0;
            if (double.TryParse(t.Text.Trim().Replace(",", "."), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v)) ms = (int)Math.Round(Math.Min(v, 100) * 1000);
            if (ms >= 1 && ms <= 65535) return true;
            ShowStatus("Enter a delay from 0.001 to 65.535 seconds.", true); return false;
        }

        /// <summary>The pause to put between added steps, or 0 for none.</summary>
        int Gap() { int ms; return F<RadioButton>("TimeNone").IsChecked == true || !ReadDelay(Tb("FixedDelay"), out ms) ? 0 : ms; }

        List<Step> Spaced(List<Step> s)
        {
            int gap = Gap(); if (gap == 0) return s;
            return s.SelectMany((x, i) => i == 0 ? new[] { x } : new[] { Step.Delay(gap), x }).ToList();
        }

        /// <summary>Adds steps after the selection, or at the end.</summary>
        void Insert(List<Step> add, bool space)
        {
            var st = Steps; var sel = SelectedSteps();
            int at = sel.Count > 0 ? sel.Last() + 1 : st.Count, gap = space ? Gap() : 0;
            if (gap > 0 && at < st.Count && !st[at].IsDelay && !add.Last().IsDelay) add.Add(Step.Delay(gap));
            if (gap > 0 && at > 0 && !st[at - 1].IsDelay && !add[0].IsDelay) add.Insert(0, Step.Delay(gap));
            st.InsertRange(at, add);
            SetSteps(st, add.Count == 1 ? new[] { at } : null);
        }

        void DeleteSteps()
        {
            StopCapture();
            var st = Steps; var sel = SelectedSteps(); if (sel.Count == 0) return;
            foreach (int i in Enumerable.Reverse(sel)) st.RemoveAt(i);
            SetSteps(st, null);
        }

        void DelayEdited()
        {
            int ms; var sel = SelectedSteps(); var st = Steps;
            if (_loading || sel.Count == 0 || !sel.All(i => st[i].IsDelay)) return;
            if (Tb("StepDelay").Text == "" && sel.Count > 1) return;   // several different delays, left alone
            if (!ReadDelay(Tb("StepDelay"), out ms)) { RefreshProps(); return; }
            if (sel.All(i => st[i].Ms == ms)) return;
            foreach (int i in sel) st[i] = Step.Delay(ms);
            SetSteps(st, sel);
        }

        void KeyStepEdited()
        {
            var sel = SelectedSteps();
            if (_loading || sel.Count != 1 || Id(Cb("StepKey")) < 0 || Id(Cb("StepAction")) < 0) return;
            var st = Steps; st[sel[0]] = new Step((byte)Id(Cb("StepAction")), (byte)Id(Cb("StepKey")), 0);
            SetSteps(st, sel);
        }

        void Move(int by)
        {
            var st = Steps; var sel = SelectedSteps();
            if (sel.Count == 0 || sel.First() + by < 0 || sel.Last() + by >= st.Count) return;
            foreach (int i in by < 0 ? sel : Enumerable.Reverse(sel).ToList()) { var t = st[i]; st.RemoveAt(i); st.Insert(i + by, t); }
            SetSteps(st, sel.Select(i => i + by).ToList());
        }

        /// <summary>Recorded keys go after the selection, or at the end; nothing is replaced.</summary>
        void StartRecording()
        {
            bool real = F<RadioButton>("TimeReal").IsChecked == true, none = F<RadioButton>("TimeNone").IsChecked == true; int gap = 0;
            if (!real && !none && !ReadDelay(Tb("FixedDelay"), out gap)) return;
            var old = Steps; var sel = SelectedSteps(); int at = sel.Count > 0 ? sel.Last() + 1 : old.Count;
            var st = old.Take(at).ToList(); var tail = old.Skip(at).ToList(); var held = new HashSet<int>(); bool first = true;
            _clock = Stopwatch.StartNew();
            F<TextBlock>("RecordText").Text = "STOP";
            ShowStatus("Recording. Press the keys, then click STOP.", false);
            Action<Step> add = x =>
            {
                int ms = first ? (at > 0 && !st[at - 1].IsDelay ? gap : 0) : real ? (int)Math.Max(1, Math.Min(65535, _clock.ElapsedMilliseconds)) : gap;
                if (ms > 0) st.Add(Step.Delay(ms));
                st.Add(x); _clock.Restart();
                SetSteps(st.Concat(tail).ToList(), null, first); first = false;
                var l = F<ListBox>("StepList"); l.ScrollIntoView(l.Items[st.Count - 1]);
            };
            _capture = (u, down) =>
            {
                if (down ? !held.Add(u) : !held.Remove(u)) return;
                // Always keep room to release whatever is still held.
                if (down && st.Count + tail.Count + 2 + 2 * held.Count > Layout.MacroEvents) { held.Remove(u); StopCapture(); ShowStatus("Recording stopped: the macro is full.", true); return; }
                add(down ? Step.Down(u) : Step.Up(u));
            };
            _finish = () => { foreach (int u in held.ToList()) add(Step.Up(u)); };
        }

        // ---------- showing it ----------

        void RefreshSteps()
        {
            var st = Steps; var l = F<ListBox>("StepList"); l.Items.Clear();
            foreach (var s in st) l.Items.Add(s);
            RefreshProps();
            var used = UsedBy(_slot);
            F<TextBlock>("MacroTime").Text = (st.Where(s => s.IsDelay).Sum(s => s.Ms) / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) + "s";
            F<TextBlock>("MacroInfo").Text = st.Count + " of " + Layout.MacroEvents + " steps. " + (used.Count == 0 ? "Not assigned to a button." : "Used by " + string.Join(", ", used) + ".");
            F<TextBlock>("NoSteps").Visibility = st.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            F<Button>("Undo").IsEnabled = _undo.Count > 0; F<Button>("Redo").IsEnabled = _redo.Count > 0;
        }

        /// <summary>The panel on the right, shown only while steps are selected.</summary>
        void RefreshProps()
        {
            bool was = _loading; _loading = true;
            var sel = SelectedSteps(); var items = F<ListBox>("StepList").Items; var pick = sel.Select(i => (Step)items[i]).ToList();
            F<CheckBox>("PickAll").IsChecked = items.Count > 0 && sel.Count == items.Count;
            F<Border>("Props").Visibility = sel.Count == 0 ? Visibility.Hidden : Visibility.Visible;
            bool delays = sel.Count > 0 && pick.All(p => p.IsDelay), key = sel.Count == 1 && pick[0].IsKey;
            F<TextBlock>("PropTitle").Text = sel.Count > 1 ? sel.Count + (delays ? " DELAYS" : " STEPS") : delays ? "DELAY" : "KEYBOARD FUNCTION";
            F<StackPanel>("PropDelay").Visibility = delays ? Visibility.Visible : Visibility.Collapsed;
            F<StackPanel>("PropKey").Visibility = key ? Visibility.Visible : Visibility.Collapsed;
            if (delays) Tb("StepDelay").Text = pick.All(p => p.Ms == pick[0].Ms) ? Step.Seconds(pick[0].Ms) : "";
            if (key) { Select(Cb("StepKey"), pick[0].A); Select(Cb("StepAction"), pick[0].Op); }
            _loading = was;
        }
    }
}
