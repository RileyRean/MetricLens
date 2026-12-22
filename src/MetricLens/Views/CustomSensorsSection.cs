using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // Compare, Custom sensors: sums, differences, ratios and products of other sensors ("CPU + GPU power", "clock per
    // watt"). Kept in ViewerSettings.CustomSensors and saved at once (a viewer choice, like Startup); computed for every
    // run when it is opened, as series "/derived/custom/<slug>", so they show in the graphs, the values table and
    // comparisons like any sensor. The open runs compute them again when the list changes.
    public static class CustomSensorsSection
    {
        sealed class Pick
        {
            public string Id = "", Text = "";
            public override string ToString() { return Text; }
        }

        public static UIElement Build(MainWindow owner, SensorCatalog catalog)
        {
            var ws = owner.Workspace;
            var defs = ws.S.CustomSensors;
            var list = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
            var name = new TextBox { Width = 220, Margin = new Thickness(0, 2, 12, 2), MaxLength = CustomSensorDef.MaxName };
            var unit = new TextBox { Width = 80, Margin = new Thickness(0, 2, 8, 2), MaxLength = CustomSensorDef.MaxUnit };
            var expr = new TextBox
            {
                Margin = new Thickness(0, 4, 0, 4), FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.Wrap, MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Top,
                MaxLength = CustomExpression.MaxLength, AcceptsReturn = false, ToolTip = Loc.T("Sensor ids in braces, numbers, + - * / and parentheses: {/amdcpu/0/power/0} + {/gpu-nvidia/0/power/0}")
            };
            var search = new SearchBox(Loc.T("Filter sensors"), 200) { Margin = new Thickness(0, 2, 8, 2), ToolTip = Loc.T("Filter the sensors by name, hardware or id") };
            var picker = new ComboBox { Width = 420, Margin = new Thickness(0, 2, 8, 2), MaxDropDownHeight = 420 };
            var insert = Ui.Button(Loc.T("Insert"));
            var state = Ui.Status();
            var add = Ui.Primary(Ui.Button(Loc.T("Add"), Loc.T("Add this custom sensor, or replace the one with the same name.")));
            var clear = Ui.Button(Loc.T("Clear"));

            // Every sensor the collector knows (the catalog) and every sensor of the open runs, once, sorted like a list.
            var picks = new List<Pick>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<SeriesInfo> addPick = s =>
            {
                if (string.IsNullOrEmpty(s.Id) || s.Id.StartsWith(CustomSensorDef.IdPrefix, StringComparison.OrdinalIgnoreCase) || !seen.Add(s.Id)) return;
                picks.Add(new Pick { Id = s.Id, Text = s.FullName + (s.Unit.Length > 0 ? " [" + s.Unit + "]" : "") + "   " + s.Id });
            };
            if (catalog != null && catalog.Sensors != null) foreach (var s in catalog.Sensors) addPick(s.ToSeries());
            foreach (var s in ws.AllSeries()) addPick(s);
            picks = picks.OrderBy(p => p.Text, StringComparer.CurrentCultureIgnoreCase).ToList();
            Action fill = () =>
            {
                string q = search.Text.Trim();
                picker.Items.Clear();
                foreach (var p in picks.Where(p => q.Length == 0 || p.Text.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0).Take(500)) picker.Items.Add(p);
                if (picker.Items.Count > 0) picker.SelectedIndex = 0;
            };
            search.Search += q => fill();
            fill();

            Action<string> put = text =>
            {
                int at = expr.CaretIndex;
                expr.Text = expr.Text.Insert(at, text);
                expr.CaretIndex = at + text.Length;
                expr.Focus();
            };
            insert.Click += (s, a) => { var p = picker.SelectedItem as Pick; if (p != null) put("{" + p.Id + "}"); };
            var ops = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var op in new[] { "+", "-", "*", "/", "(", ")" })
            {
                string o = op;
                var b = Ui.Button(o == "*" ? "×" : o == "/" ? "÷" : o == "-" ? "−" : o, Loc.F("Insert {0}", o));
                b.MinWidth = 30;
                b.Margin = new Thickness(0, 0, 4, 0);
                b.Click += (s, a) => put(o == "(" || o == ")" ? o : " " + o + " ");
                ops.Children.Add(b);
            }

            Func<CustomSensorDef> current = () => new CustomSensorDef { Name = name.Text.Trim(), Unit = unit.Text.Trim(), Expression = expr.Text.Trim() };
            Action check = () =>
            {
                var d = current();
                if (d.Name.Length == 0 && d.Expression.Length == 0) { state.Text = ""; return; }
                // A definition with the same name replaces the old one, so it does not count as taken.
                string why = CustomSensors.Check(d, defs.Where(x => x.Slug != d.Slug).Concat(new[] { d }));
                if (why == null)
                {
                    string err;
                    var e = CustomExpression.Parse(d.Expression, out err);
                    var missing = e.Refs.Where(id => !seen.Contains(id)).ToList();
                    state.Text = Loc.F("OK: {0} from {1} sensors.", d.Id, e.Refs.Count) + (missing.Count > 0 ? Loc.F(" Not known here (computed only in runs that have it): {0}", string.Join(", ", missing)) : "");
                    state.Foreground = missing.Count > 0 ? Ui.Warn : Ui.Good;
                }
                else { state.Text = why; state.Foreground = Ui.Warn; }
                add.Content = defs.Any(x => x.Slug == d.Slug) ? Loc.T("Update") : Loc.T("Add");
            };
            name.TextChanged += (s, a) => check();
            unit.TextChanged += (s, a) => check();
            expr.TextChanged += (s, a) => check();

            Action show = null;
            Action changed = () =>
            {
                ws.S.Save();
                show();
            };
            show = () =>
            {
                list.Children.Clear();
                if (defs.Count == 0) list.Children.Add(Ui.Note(Loc.T("No custom sensors yet. Example: CPU + GPU power, unit W, {CPU package power} + {GPU power} picked from the list of sensors.")));
                foreach (var d in defs.ToList())
                {
                    var def = d;
                    var edit = Ui.Button(Loc.T("Edit"));
                    var remove = Ui.Button(Loc.T("Remove"));
                    edit.Click += (s, a) => { name.Text = def.Name; unit.Text = def.Unit; expr.Text = def.Expression; };
                    remove.Click += (s, a) =>
                    {
                        defs.Remove(def);
                        changed();
                        ws.RefreshCustom();
                    };
                    var bad = CustomSensors.Check(def, defs);
                    var text = new StackPanel();
                    text.Children.Add(new TextBlock { Text = def.Name + (def.Unit.Length > 0 ? "  [" + def.Unit + "]" : ""), FontWeight = FontWeights.SemiBold });
                    text.Children.Add(new TextBlock { Text = def.Expression, FontFamily = new FontFamily("Consolas"), Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, FontSize = 13 });
                    text.Children.Add(new TextBlock { Text = bad ?? def.Id, Foreground = bad != null ? Ui.Warn : Ui.Muted, FontSize = 13 });
                    var buttons = Ui.Buttons(edit, remove);
                    buttons.Margin = new Thickness(8, 0, 0, 0);
                    buttons.VerticalAlignment = VerticalAlignment.Center;
                    var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                    DockPanel.SetDock(buttons, Dock.Right);
                    row.Children.Add(buttons);
                    row.Children.Add(text);
                    list.Children.Add(new Border { Child = row, BorderBrush = Ui.Br("#434953"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 2, 0, 4) });
                }
            };
            add.Click += (s, a) =>
            {
                var d = current();
                string why = CustomSensors.Check(d, defs.Where(x => x.Slug != d.Slug).Concat(new[] { d }));
                if (why != null) { state.Text = why; state.Foreground = Ui.Warn; return; }
                int i = defs.FindIndex(x => x.Slug == d.Slug);
                if (i >= 0) defs[i] = d;
                else
                {
                    if (defs.Count >= CustomSensors.MaxDefinitions) { state.Text = Loc.F("Up to {0} custom sensors.", CustomSensors.MaxDefinitions); state.Foreground = Ui.Warn; return; }
                    defs.Add(d);
                }
                changed();
                // Shown at once in the open runs (ticked in Shown sensors).
                ws.RefreshCustom(new[] { d.Id });
                state.Text = i >= 0 ? Loc.F("Updated {0} ({1}). Open runs show it now; it is computed for every run you open.", d.Name, d.Id) : Loc.F("Added {0} ({1}). Open runs show it now; it is computed for every run you open.", d.Name, d.Id);
                state.Foreground = Ui.Good;
            };
            clear.Click += (s, a) => { name.Text = ""; unit.Text = ""; expr.Text = ""; state.Text = ""; };
            show();

            return Ui.Stack(Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("Your sensors")),
                Ui.Note(Loc.T("Computed from other sensors, such as CPU + GPU power or clock per watt. They show in the graphs and tables like any sensor.")),
                list,
                Ui.More(Loc.T("They are computed when a run is opened (no reading where an input has none or on a division by zero), with the same id in every run. Recordings are not changed.")))),
                Ui.Card(Ui.Stack(
                Ui.Title(Loc.T("New custom sensor")),
                Ui.Row(Loc.T("Name"), name, new TextBlock { Text = Loc.T("Unit"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) }, unit,
                    new TextBlock { Text = Loc.T("(W, MHz/W, °C …)"), Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center }),
                Ui.Row(Loc.T("Sensor"), search, picker, insert),
                Ui.Row(Loc.T("Operators"), ops),
                expr,
                state,
                Ui.Buttons(add, clear))));
        }
    }
}
