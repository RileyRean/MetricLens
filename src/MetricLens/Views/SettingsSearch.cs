using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // The search bar on top of the settings page (Ctrl+F): finds any setting by its text (titles, notes, check boxes,
    // buttons, and their tooltips), scrolls to it and highlights it for a moment. Enter goes to the next hit. Folded
    // "Advanced" parts that hold a hit are opened.
    public sealed class SettingsSearch : Border
    {
        readonly ScrollViewer _scroll;
        readonly FrameworkElement _page;
        readonly SearchBox _box = new SearchBox(Loc.T("Find a setting (Ctrl+F)"), 300);
        readonly TextBlock _count = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        readonly DispatcherTimer _fade = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        List<FrameworkElement> _hits = new List<FrameworkElement>();
        int _at = -1;
        FrameworkElement _lit;
        object _litWas;
        static Brush Glow;
        static SettingsSearch() { Theme.Use(() => Glow = Ui.Br("#663A5FCD")); }

        public SettingsSearch(ScrollViewer scroll, FrameworkElement page)
        {
            _scroll = scroll;
            _page = page;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 8, 18, 8) };
            row.Children.Add(_box);
            row.Children.Add(_count);
            Child = row;
            Background = Ui.Br("#B3141416");
            BorderBrush = Ui.Br("#2E2F36");
            BorderThickness = new Thickness(0, 0, 0, 1);
            _box.Search += Find;
            _box.Next += () => Go(_at + 1);
            _fade.Tick += (s, a) => { _fade.Stop(); Unlight(); };
        }

        public void FocusBox() { _box.FocusBox(); }

        // Every element that shows text, in page order, with its text (and tooltip).
        static IEnumerable<KeyValuePair<FrameworkElement, string>> Texts(DependencyObject root)
        {
            foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                var fe = c as FrameworkElement;
                if (fe != null)
                {
                    string text = null;
                    if (fe is TextBlock) text = ((TextBlock)fe).Text;
                    else if (fe is ContentControl && ((ContentControl)fe).Content is string) text = (string)((ContentControl)fe).Content;
                    string tip = fe.ToolTip as string;
                    if (!string.IsNullOrWhiteSpace(text) || !string.IsNullOrWhiteSpace(tip))
                        yield return new KeyValuePair<FrameworkElement, string>(fe, (text ?? "") + "\n" + (tip ?? ""));
                    // The sensor tree is long and has its own filter: not searched.
                    if (fe is TreeView) continue;
                }
                foreach (var x in Texts(c)) yield return x;
            }
        }

        void Find(string q)
        {
            Unlight();
            _hits.Clear();
            _at = -1;
            if (q.Length == 0) { _count.Text = ""; return; }
            var words = RunSearch.Words(q);
            var all = Texts(_page).ToList();
            // Hits in the visible text first, then those found only in a tooltip.
            var inText = all.Where(kv => RunSearch.Matches(words, new[] { kv.Value.Split('\n')[0] }, null)).Select(kv => kv.Key);
            var inTip = all.Where(kv => RunSearch.Matches(words, new[] { kv.Value }, null)).Select(kv => kv.Key);
            _hits = inText.Concat(inTip).Distinct().ToList();
            if (_hits.Count == 0) { _count.Text = Loc.T("Not found"); return; }
            Go(0);
        }

        void Go(int i)
        {
            if (_hits.Count == 0) return;
            _at = ((i % _hits.Count) + _hits.Count) % _hits.Count;
            var e = _hits[_at];
            _count.Text = Loc.F("{0} of {1}", _at + 1, _hits.Count) + (_hits.Count > 1 ? Loc.T("  ·  Enter: next") : "");
            // Open folded parts on the way up.
            for (DependencyObject d = e; d != null && d != _page; d = LogicalTreeHelper.GetParent(d))
            {
                var ex = d as Expander;
                if (ex != null && !ex.IsExpanded) ex.IsExpanded = true;
            }
            _scroll.UpdateLayout();
            try
            {
                if (!e.IsVisible) { _count.Text += Loc.T("  (hidden by another choice)"); return; }
                double y = e.TransformToAncestor(_page).Transform(new Point(0, 0)).Y;
                _scroll.ScrollToVerticalOffset(Math.Max(0, y - 90));
            }
            catch { e.BringIntoView(); }
            Light(e);
        }

        void Light(FrameworkElement e)
        {
            Unlight();
            var tb = e as TextBlock;
            var c = e as Control;
            if (tb != null) { _litWas = tb.ReadLocalValue(TextBlock.BackgroundProperty); tb.Background = Glow; }
            else if (c != null) { _litWas = c.ReadLocalValue(Control.BackgroundProperty); c.Background = Glow; }
            else return;
            _lit = e;
            _fade.Stop();
            _fade.Start();
        }

        void Unlight()
        {
            var e = _lit;
            _lit = null;
            if (e == null) return;
            var dp = e is TextBlock ? TextBlock.BackgroundProperty : Control.BackgroundProperty;
            if (_litWas == DependencyProperty.UnsetValue) e.ClearValue(dp); else e.SetValue(dp, _litWas);
        }

        // For the UI pictures.
        public void SearchForShot(string q) { _box.Text = q; Find(q); }
    }
}
