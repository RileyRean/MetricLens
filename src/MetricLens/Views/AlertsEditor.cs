using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MetricLens.Collector;

namespace MetricLens.Viewer
{
    // The alert rules of Settings, Alerts: one line per rule (on, sensor, above or below, threshold, for how long, how
    // long before it may fire again, remove), Add rule below them. Read back with TryRead when the page saves.
    public sealed class AlertsEditor : StackPanel
    {
        sealed class Choice
        {
            public string Id { get; set; }
            public string Label { get; set; }
            public string Unit { get; set; }
            public override string ToString() { return Label; }
        }

        sealed class Line
        {
            public AlertRule Rule;
            public CheckBox On;
            public ComboBox Sensor, Compare;
            public TextBox Threshold, Seconds, Cooldown;
            public TextBlock Unit;
            public FrameworkElement Condition;
            public TextBlock AnyError;
        }

        readonly List<Line> _lines = new List<Line>();
        readonly StackPanel _rows = new StackPanel();
        readonly List<Choice> _choices = new List<Choice>();

        public AlertsEditor(IEnumerable<AlertRule> rules, SensorCatalog catalog, CollectorSettings s)
        {
            foreach (var id in AlertTargets.Shortcuts)
                _choices.Add(new Choice { Id = id, Label = AlertTargets.Label(id), Unit = AlertTargets.UnitOf(id) });
            // Any recorded sensor of the catalog can be watched too.
            if (catalog != null)
                foreach (var x in catalog.Sensors.Where(s.IsRecorded).OrderBy(x => x.Hardware).ThenBy(x => Data.Units.Rank(x.Type)).ThenBy(x => x.Name))
                    _choices.Add(new Choice { Id = x.Id, Label = (x.Hardware.Length > 0 ? x.Hardware + " / " : "") + x.Name + (x.Unit.Length > 0 ? " [" + x.Unit + "]" : ""), Unit = x.Unit ?? "" });
            Children.Add(_rows);
            var add = Ui.Button(Loc.T("Add rule"), Loc.T("A new rule (CPU temperature above 95 °C for 10 s); change it before you save."));
            add.Click += (o, a) => AddLine(new AlertRule(AlertTargets.CpuTemp, false, 95, 10));
            var defaults = Ui.Button(Loc.T("Default rules"), Loc.T("Replace the list with the rules MetricLens starts with."));
            defaults.Click += (o, a) =>
            {
                if (MessageBox.Show(Window.GetWindow(this), Loc.T("Replace the alert rules with the default ones?"), Loc.T("Alerts"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                Fill(CollectorSettings.DefaultAlerts());
            };
            Children.Add(Ui.Buttons(add, defaults));
            Fill(rules);
        }

        void Fill(IEnumerable<AlertRule> rules)
        {
            _lines.Clear();
            _rows.Children.Clear();
            foreach (var r in rules ?? Enumerable.Empty<AlertRule>()) AddLine(r);
        }

        void AddLine(AlertRule rule)
        {
            var l = new Line { Rule = rule };
            l.On = new CheckBox { IsChecked = rule.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = Loc.T("On or off") };
            l.Sensor = new ComboBox { Width = 230, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var choices = new List<Choice>(_choices);
            var current = choices.FirstOrDefault(c => string.Equals(c.Id, rule.Sensor, StringComparison.OrdinalIgnoreCase));
            if (current == null)
            {
                // A sensor that is not recorded now (or another PC's): kept, so saving does not lose it.
                current = new Choice { Id = rule.Sensor, Label = Loc.F("{0} (not recorded)", rule.Sensor), Unit = "" };
                choices.Add(current);
            }
            l.Sensor.ItemsSource = choices;
            l.Sensor.SelectedItem = current;
            l.Sensor.ToolTip = Loc.T("What to watch. The CPU and GPU entries find the right sensor on any PC; a sensor must be recorded to be watched.");
            l.Compare = new ComboBox { Width = 76, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            l.Compare.Items.Add(Loc.T("above"));
            l.Compare.Items.Add(Loc.T("below"));
            l.Compare.SelectedIndex = rule.Below ? 1 : 0;
            l.Threshold = Ui.Number(60);
            l.Threshold.Text = rule.Threshold.ToString("0.##", CultureInfo.CurrentCulture);
            l.Unit = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Muted, MinWidth = 24, Margin = new Thickness(0, 0, 8, 0) };
            l.Seconds = Ui.Number(48);
            l.Seconds.Text = rule.Seconds.ToString(CultureInfo.InvariantCulture);
            l.Seconds.ToolTip = Loc.T("How long the value must stay past the threshold, in seconds (0 = at the first reading).");
            l.Cooldown = Ui.Number(56);
            l.Cooldown.Text = rule.CooldownSeconds.ToString(CultureInfo.InvariantCulture);
            l.Cooldown.ToolTip = Loc.T("After an alert, the same rule waits this many seconds before it can fire again.");

            var cond = new StackPanel { Orientation = Orientation.Horizontal };
            cond.Children.Add(l.Compare);
            cond.Children.Add(l.Threshold);
            cond.Children.Add(l.Unit);
            cond.Children.Add(Muted(Loc.T("for")));
            cond.Children.Add(l.Seconds);
            cond.Children.Add(Muted(Loc.T("s")));
            l.Condition = cond;
            // A hardware-error rule shows this in the condition's place; the condition is only hidden (it keeps its
            // room), so "again after" lines up with the other rows.
            l.AnyError = Muted(Loc.T("on every hardware error"));
            var condCell = new Grid { VerticalAlignment = VerticalAlignment.Center };
            condCell.Children.Add(cond);
            condCell.Children.Add(l.AnyError);

            var remove = Ui.Tool("\uE711", null, Loc.T("Remove this rule"));
            remove.Foreground = Ui.Muted;
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var left = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(l.On);
            left.Children.Add(l.Sensor);
            left.Children.Add(condCell);
            left.Children.Add(Muted(Loc.T("again after")));
            left.Children.Add(l.Cooldown);
            left.Children.Add(Muted(Loc.T("s")));
            row.Children.Add(left);
            remove.Click += (o, a) => { _lines.Remove(l); _rows.Children.Remove(row); };
            l.Sensor.SelectionChanged += (o, a) => ShowKind(l);
            ShowKind(l);
            _lines.Add(l);
            _rows.Children.Add(row);
        }

        static TextBlock Muted(string text)
        {
            return new TextBlock { Text = text, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        }

        // A hardware-error rule has no threshold: it fires on every WHEA event (after its cooldown).
        static void ShowKind(Line l)
        {
            var c = l.Sensor.SelectedItem as Choice;
            bool whea = c != null && c.Id == AlertTargets.Whea;
            l.Condition.Visibility = whea ? Visibility.Hidden : Visibility.Visible;
            l.AnyError.Visibility = whea ? Visibility.Visible : Visibility.Collapsed;
            l.Unit.Text = c != null ? c.Unit : "";
        }

        public bool TryRead(out List<AlertRule> rules, out string error)
        {
            rules = new List<AlertRule>();
            error = "";
            int n = 0;
            foreach (var l in _lines)
            {
                n++;
                var c = l.Sensor.SelectedItem as Choice;
                if (c == null) { error = Loc.F("Alert rule {0}: choose a sensor.", n); return false; }
                double th = 0;
                int sec = 0, cool;
                bool whea = c.Id == AlertTargets.Whea;
                if (!whea && !double.TryParse(l.Threshold.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out th) && !double.TryParse(l.Threshold.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out th))
                { error = Loc.F("Alert rule {0}: the threshold must be a number.", n); return false; }
                if (double.IsNaN(th) || double.IsInfinity(th)) { error = Loc.F("Alert rule {0}: the threshold must be a number.", n); return false; }
                if (!whea && (!int.TryParse(l.Seconds.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out sec) || sec < 0 || sec > 3600))
                { error = Loc.F("Alert rule {0}: the time must be 0 to 3600 s.", n); return false; }
                if (!int.TryParse(l.Cooldown.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out cool) || cool < 0 || cool > 86400)
                { error = Loc.F("Alert rule {0}: 'again after' must be 0 to 86400 s.", n); return false; }
                rules.Add(new AlertRule
                {
                    // A name typed into settings.json by hand stays while the rule is the same kind.
                    Name = string.Equals(l.Rule.Sensor, c.Id, StringComparison.OrdinalIgnoreCase) ? l.Rule.Name ?? "" : "",
                    Enabled = l.On.IsChecked == true,
                    Sensor = c.Id,
                    Below = !whea && l.Compare.SelectedIndex == 1,
                    Threshold = whea ? 0 : th,
                    Seconds = sec,
                    CooldownSeconds = cool
                });
            }
            return true;
        }
    }
}
