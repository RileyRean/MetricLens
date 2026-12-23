using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // One number of many runs: a point per run in the table's order, a dashed line at the run they are compared with, and a
    // thin line from there to each point, so better and worse show at a glance. The scale does not start at zero (runs of one
    // benchmark are often a few percent apart). Runs ticked for the graphs are ringed. A click ticks a run.
    public sealed class ManyRunsChart : FrameworkElement
    {
        static readonly Typeface Face = new Typeface(Ui.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        const double Left = 64, Right = 16, Top = 22, Bottom = 22;

        ManyRuns _data;
        ManyColumn _column;
        List<ManyRun> _order = new List<ManyRun>();
        Func<ManyRun, bool> _ticked = r => false;
        int _hover = -1;

        public event Action<ManyRun> Clicked;

        public ManyRunsChart()
        {
            Height = 190;
            ClipToBounds = true;
            System.Windows.Controls.ToolTipService.SetInitialShowDelay(this, 0);
        }

        public void Show(ManyRuns data, ManyColumn column, List<ManyRun> order, Func<ManyRun, bool> ticked)
        {
            _data = data;
            _column = column;
            _order = order.Where(r => !double.IsNaN(ManyRuns.Value(r, column.Key))).ToList();
            _ticked = ticked;
            _hover = -1;
            ToolTip = null;
            InvalidateVisual();
        }

        FormattedText Text(string s, double size, Brush b)
        {
            return new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        double X(int i) { return Left + (i + 0.5) / Math.Max(1, _order.Count) * Math.Max(1, ActualWidth - Left - Right); }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            if (_order.Count == 0 || w < Left + Right + 10 || h < Top + Bottom + 10) return;
            var values = _order.Select(r => ManyRuns.Value(r, _column.Key)).ToList();
            double lo = values.Min(), hi = values.Max(), pad = Math.Max((hi - lo) * 0.12, Math.Max(Math.Abs(hi) * 0.01, 0.1));
            lo -= pad;
            hi += pad;
            Func<double, double> y = v => Top + (hi - v) / (hi - lo) * (h - Top - Bottom);
            var grid = new Pen(Ui.Br("#434953"), 1);
            double step = HistoryChart.NiceStep(hi - lo);
            for (double v = Math.Ceiling(lo / step) * step; v <= hi; v += step)
            {
                double at = Math.Round(y(v)) + 0.5;
                dc.DrawLine(grid, new Point(Left, at), new Point(w - Right, at));
                var t = Text(Math.Abs(v) < step * 1e-9 ? "0" : v.ToString(step < 1 ? "#,0.##" : "#,0.#", CultureInfo.CurrentCulture), 11, Ui.Muted);
                dc.DrawText(t, new Point(Left - 8 - t.Width, at - t.Height / 2));
            }
            if (_column.Unit.Length > 0) dc.DrawText(Text(_column.Unit, 11, Ui.Muted), new Point(4, 2));

            double b = _data.Baseline != null ? ManyRuns.Value(_data.Baseline, _column.Key) : double.NaN;
            if (!double.IsNaN(b))
            {
                double at = Math.Round(y(b)) + 0.5;
                dc.DrawLine(new Pen(Ui.Muted, 1) { DashStyle = DashStyles.Dash }, new Point(Left, at), new Point(w - Right, at));
                var stem = new Pen(Ui.Slots[0], 1.5);
                dc.PushOpacity(0.45);
                for (int i = 0; i < values.Count; i++) dc.DrawLine(stem, new Point(X(i), at), new Point(X(i), y(values[i])));
                dc.Pop();
            }
            // Smaller points when they would touch.
            double size = Math.Max(2, Math.Min(4.5, (w - Left - Right) / values.Count * 0.35)), right = double.MinValue;
            for (int i = 0; i < values.Count; i++)
            {
                var r = _order[i];
                var p = new Point(X(i), y(values[i]));
                bool isBase = ReferenceEquals(r, _data.Baseline);
                if (_ticked(r)) dc.DrawEllipse(null, new Pen(Ui.Text, 1.5), p, size + 4, size + 4);
                dc.DrawEllipse(i == _hover ? Ui.Text : isBase ? Ui.Muted : Ui.Slots[0], null, p, size, size);
                // Names under the points, as many as fit.
                double room = (w - Left - Right) / values.Count;
                var t = Text(r.Name, 11, Ui.Muted);
                t.MaxLineCount = 1;
                t.Trimming = TextTrimming.CharacterEllipsis;
                t.MaxTextWidth = Math.Max(70, room - 6);
                double x = Math.Max(Left, Math.Min(w - Right - t.Width, p.X - t.Width / 2));
                if (x < right + 8) continue;
                dc.DrawText(t, new Point(x, h - Bottom + 5));
                right = x + t.Width;
            }
        }

        // The run in whose column the mouse is.
        int Hit(Point m)
        {
            if (_order.Count == 0 || m.X < Left || m.X > ActualWidth - Right) return -1;
            return Math.Max(0, Math.Min(_order.Count - 1, (int)((m.X - Left) / Math.Max(1, ActualWidth - Left - Right) * _order.Count)));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = Hit(e.GetPosition(this));
            if (i == _hover) return;
            _hover = i;
            Cursor = i >= 0 ? Cursors.Hand : Cursors.Arrow;
            ToolTip = i >= 0 ? Tip(_order[i]) : null;
            InvalidateVisual();
        }

        string Tip(ManyRun r)
        {
            string diff = _data.DifferenceText(r, _column);
            return r.Name + "\n" + r.Item.Started.ToString("f", CultureInfo.CurrentCulture) + "\n" + _column.Label + ": " + _data.Text(r, _column) + " " + (_column.Unit.Length > 0 ? _column.Unit : _data.OwnUnit(r, _column))
                + (ReferenceEquals(r, _data.Baseline) ? "  ·  " + Loc.T("the baseline") : diff.Length > 0 ? "  ·  " + diff : "");
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            if (_hover < 0) return;
            _hover = -1;
            ToolTip = null;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            int i = Hit(e.GetPosition(this));
            var h = Clicked;
            if (i < 0 || h == null) return;
            e.Handled = true;
            h(_order[i]);
        }
    }
}
