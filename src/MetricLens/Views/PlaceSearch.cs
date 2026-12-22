using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // The search box on top of the window (Ctrl+F), from RogControl: finds a place, a tab or any setting by its text (or its
    // tooltip), opens its page, unfolds what hides it and marks it for a moment.
    public sealed class PlaceSearch : Grid
    {
        sealed class Hit
        {
            public string Text;
            public PlaceView.Tab Tab;
            // null: the page itself.
            public FrameworkElement Element;
            public int Rank, Pos;
        }

        readonly MainWindow _w;
        readonly TextBox _query = new TextBox { Height = 36, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(32, 2, 8, 2) };
        readonly TextBlock _hint;
        readonly ListBox _results;
        readonly Popup _popup;
        readonly DispatcherTimer _delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };

        public PlaceSearch(MainWindow w)
        {
            _w = w;
            AutomationProperties.SetName(_query, Loc.T("Find a setting"));
            _hint = new TextBlock { Text = Loc.T("Find a setting (Ctrl+F)"), Foreground = Ui.Muted, Margin = new Thickness(36, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            Children.Add(_query);
            Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M6,0.8 A5.2,5.2 0 1 1 5.99,0.8 M9.8,9.8 L14,14"), Stroke = Ui.Muted, StrokeThickness = 1.6, Width = 15, Height = 15,
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
            });
            Children.Add(_hint);

            _results = new ListBox { ItemContainerStyle = Application.Current.TryFindResource("SearchItem") as Style, Focusable = false };
            ScrollViewer.SetHorizontalScrollBarVisibility(_results, ScrollBarVisibility.Disabled);
            var box = new Border
            {
                Background = Ui.Br("#1B1E22"), BorderBrush = Ui.Br("#6B7380"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4), MaxHeight = 440, Child = _results
            };
            TextElement.SetFontFamily(box, Ui.Font);
            TextElement.SetFontSize(box, 15);
            _popup = new Popup { PlacementTarget = _query, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4, Child = box };
            _popup.Opened += (s, a) => box.Width = Math.Max(400, _query.ActualWidth);

            _delay.Tick += (s, a) => { _delay.Stop(); Search(); };
            _query.TextChanged += (s, a) =>
            {
                _hint.Visibility = _query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                _delay.Stop();
                _delay.Start();
            };
            _query.GotKeyboardFocus += (s, a) => { if (_results.Items.Count > 0 && _query.Text.Trim().Length >= 2) _popup.IsOpen = true; };
            _query.PreviewKeyDown += OnKey;
            _results.PreviewMouseLeftButtonUp += (s, a) =>
            {
                var item = ItemsControl.ContainerFromElement(_results, a.OriginalSource as DependencyObject) as ListBoxItem;
                var row = item != null ? item.Content as FrameworkElement : null;
                if (row != null) Go(row.Tag as Hit);
            };
        }

        public void FocusBox() { _query.Focus(); _query.SelectAll(); }

        void OnKey(object sender, KeyEventArgs e)
        {
            int n = _results.Items.Count;
            switch (e.Key)
            {
                case Key.Down:
                case Key.Up:
                    if (n > 0)
                    {
                        _popup.IsOpen = true;
                        _results.SelectedIndex = Math.Max(0, Math.Min(n - 1, _results.SelectedIndex + (e.Key == Key.Down ? 1 : -1)));
                        _results.ScrollIntoView(_results.SelectedItem);
                    }
                    e.Handled = true;
                    break;
                case Key.Enter:
                    // Typed and Enter at once: the list may still be the one of the text before.
                    if (_delay.IsEnabled || n == 0) { _delay.Stop(); Search(); }
                    var sel = _results.SelectedItem as FrameworkElement;
                    if (sel != null) Go(sel.Tag as Hit);
                    e.Handled = true;
                    break;
                case Key.Escape:
                    _popup.IsOpen = false;
                    _query.Clear();
                    e.Handled = true;
                    break;
            }
        }

        void Search()
        {
            _results.Items.Clear();
            string q = _query.Text.Trim();
            if (q.Length < 2) { _popup.IsOpen = false; return; }
            _w.BuildSettings();
            var words = RunSearch.Words(q);
            var hits = new List<Hit>();
            var seen = new HashSet<string>();
            foreach (var place in _w.PlaceViews)
            {
                Consider(hits, seen, words, Loc.Of(place.Def.Name), null, place.Tabs[0], null, 0);
                foreach (var tab in place.Tabs)
                {
                    if (tab.Def.Label.Length > 0) Consider(hits, seen, words, Loc.Of(tab.Def.Label), null, tab, null, 0);
                    // Settings and the stress test. Home, the recordings and the graphs show data, not settings.
                    if (tab.Content != null && (tab.Def.FromSettings || tab.Def.Key == "Stress test")) Collect(tab.Content, tab, words, hits, seen);
                }
            }
            foreach (var h in hits.OrderBy(h => h.Rank).ThenBy(h => h.Pos).ThenBy(h => h.Text.Length).Take(40))
            {
                var row = new StackPanel { Tag = h };
                row.Children.Add(new TextBlock { Text = Snippet(h.Text, words[0]), TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = h.Rank == 0 ? FontWeights.SemiBold : FontWeights.Normal });
                row.Children.Add(new TextBlock { Text = h.Tab.Where, Foreground = Ui.Muted, FontSize = 13 });
                AutomationProperties.SetName(row, h.Text + ", " + h.Tab.Where);
                _results.Items.Add(row);
            }
            if (_results.Items.Count == 0) _results.Items.Add(new TextBlock { Text = Loc.F("Nothing found for '{0}'.", q), Foreground = Ui.Muted, IsHitTestVisible = false });
            else _results.SelectedIndex = 0;
            _popup.IsOpen = true;
        }

        static void Collect(DependencyObject node, PlaceView.Tab tab, List<string> words, List<Hit> hits, HashSet<string> seen)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            {
                var fe = child as FrameworkElement;
                // Parts another choice hides cannot be shown; the sensor tree is long and has its own filter.
                if (fe != null && (fe.Visibility != Visibility.Visible || fe is TreeView)) continue;
                string text = null;
                int rank = 0;
                var tb = child as TextBlock;
                var cc = child as ContentControl;
                if (tb != null) { text = tb.Text; rank = tb.FontWeight >= FontWeights.SemiBold || tb.FontSize >= 17 ? 0 : 1; }
                else if (cc != null) text = cc.Content as string;
                if (fe != null && (!string.IsNullOrWhiteSpace(text) || fe.ToolTip is string)) Consider(hits, seen, words, text ?? "", fe.ToolTip as string, tab, fe, rank);
                var hc = child as HeaderedContentControl;
                if (hc != null && hc.Header is DependencyObject)
                {
                    var head = hc.Header as TextBlock;
                    if (head != null) Consider(hits, seen, words, head.Text, null, tab, hc, 0);
                    var body = hc.Content as FrameworkElement;
                    // The content itself may be the text (a fold-out with one note).
                    if (body is TextBlock) Consider(hits, seen, words, ((TextBlock)body).Text, null, tab, body, 1);
                    else if (body != null) Collect(body, tab, words, hits, seen);
                    continue;
                }
                if (tb == null) Collect(child, tab, words, hits, seen);
            }
        }

        static void Consider(List<Hit> hits, HashSet<string> seen, List<string> words, string text, string tip, PlaceView.Tab tab, FrameworkElement el, int rank)
        {
            string flat = Flat(text);
            if (!RunSearch.Matches(words, new[] { flat }, null))
            {
                // Found only in the tooltip: listed last, by the control's own text.
                if (string.IsNullOrEmpty(tip) || !RunSearch.Matches(words, new[] { flat + " " + Flat(tip) }, null)) return;
                rank = 2;
                if (flat.Length == 0) flat = Flat(tip);
            }
            if (flat.Length == 0 || !seen.Add(tab.Def.Key + "\u0001" + flat)) return;
            hits.Add(new Hit { Text = flat, Tab = tab, Element = el, Rank = rank, Pos = Math.Max(0, flat.IndexOf(words[0], StringComparison.CurrentCultureIgnoreCase)) });
        }

        static string Flat(string t) { return (t ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim(); }

        static string Snippet(string text, string word)
        {
            if (text.Length <= 90) return text;
            int i = Math.Max(0, text.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) - 30);
            string s = text.Substring(i, Math.Min(90, text.Length - i));
            return (i > 0 ? "…" : "") + s + (i + s.Length < text.Length ? "…" : "");
        }

        void Go(Hit h)
        {
            if (h == null) return;
            _popup.IsOpen = false;
            _query.Clear();
            _w.ShowPage(h.Tab.Def.Key);
            if (h.Element == null) { if (h.Tab.Scroll != null) h.Tab.Scroll.ScrollToTop(); return; }
            var self = h.Element as Expander;
            if (self != null) self.IsExpanded = true;
            for (var p = LogicalTreeHelper.GetParent(h.Element); p != null; p = LogicalTreeHelper.GetParent(p))
            {
                var ex = p as Expander;
                if (ex != null) ex.IsExpanded = true;
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!h.Element.IsVisible) return;
                if (h.Tab.Scroll == null) h.Element.BringIntoView();
                else
                {
                    h.Tab.Scroll.UpdateLayout();
                    try { h.Tab.Scroll.ScrollToVerticalOffset(Math.Max(0, h.Element.TransformToAncestor(h.Tab.Content).Transform(new Point(0, 0)).Y - 90)); }
                    catch (InvalidOperationException) { h.Element.BringIntoView(); }
                }
                if (h.Element.Focusable) h.Element.Focus();
                Flash(h.Element);
            }));
        }

        static void Flash(FrameworkElement el)
        {
            var layer = AdornerLayer.GetAdornerLayer(el);
            if (layer == null) return;
            var mark = new Mark(el);
            layer.Add(mark);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
            t.Tick += (s, a) => { t.Stop(); layer.Remove(mark); };
            t.Start();
        }

        sealed class Mark : Adorner
        {
            readonly Pen _edge = new Pen(Ui.Br("#F0F1F3"), 2);
            public Mark(UIElement el) : base(el) { IsHitTestVisible = false; }
            protected override void OnRender(DrawingContext dc)
            {
                var r = new Rect(AdornedElement.RenderSize);
                r.Inflate(6, 4);
                dc.DrawRoundedRectangle(Ui.Br("#30F0F1F3"), _edge, r, 6, 6);
            }
        }

        internal void Reset() { _query.Clear(); _delay.Stop(); _popup.IsOpen = false; }

        // For the UI pictures: the results of a search, without the pop-up (a window of its own that a picture misses).
        internal FrameworkElement ResultsForShot(string q)
        {
            _query.Text = q;
            _delay.Stop();
            Search();
            _popup.IsOpen = false;
            var box = _popup.Child as FrameworkElement;
            _popup.Child = null;
            return box;
        }
    }
}
