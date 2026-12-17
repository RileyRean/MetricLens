using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MetricLens.Data;

namespace MetricLens.Viewer
{
    // Settings, Custom sensors: sums, differences, ratios and products of other sensors ("CPU + GPU power", "clock per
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
                Margin = new Thickness(0, 4, 0, 4), FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.Wrap, MinHeight = 44,
                MaxLength = CustomExpression.MaxLength, AcceptsReturn = false, ToolTip = "Sensor ids in braces, numbers, + - * / and parentheses: {/amdcpu/0/power/0} + {/gpu-nvidia/0/power/0}"
            };
            var search = new TextBox { Width = 200, Margin = new Thickness(0, 2, 8, 2), ToolTip = "Filter the sensors by name, hardware or id" };
            var picker = new ComboBox { Width = 420, Margin = new Thickness(0, 2, 8, 2), MaxDropDownHeight = 420 };
            var insert = Ui.Button("Insert");
            var state = Ui.Status();
            var add = Ui.Button("Add", "Add this custom sensor, or replace the one with the same name.");
            var clear = Ui.Button("Clear");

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
            search.TextChanged += (s, a) => fill();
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
                var b = Ui.Button(o == "*" ? "×" : o == "/" ? "÷" : o == "-" ? "−" : o, "Insert " + o);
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
                    state.Text = "OK: " + d.Id + " from " + e.Refs.Count + " sensors." + (missing.Count > 0 ? " Not known here (computed only in runs that have it): " + string.Join(", ", missing) : "");
                    state.Foreground = missing.Count > 0 ? Ui.Warn : Ui.Good;
                }
                else { state.Text = why; state.Foreground = Ui.Warn; }
                add.Content = defs.Any(x => x.Slug == d.Slug) ? "Update" : "Add";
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
                if (defs.Count == 0) list.Children.Add(Ui.Note("No custom sensors yet. Example: CPU + GPU power, unit W, {CPU package power} + {GPU power} picked from the list below."));
                foreach (var d in defs.ToList())
                {
                    var def = d;
                    var edit = Ui.Button("Edit");
                    var remove = Ui.Button("Remove");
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
                    text.Children.Add(new TextBlock { Text = def.Expression, FontFamily = new FontFamily("Consolas"), Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, FontSize = 11.5 });
                    text.Children.Add(new TextBlock { Text = bad ?? def.Id, Foreground = bad != null ? Ui.Warn : Ui.Muted, FontSize = 11 });
                    var buttons = Ui.Buttons(edit, remove);
                    buttons.Margin = new Thickness(8, 0, 0, 0);
                    buttons.VerticalAlignment = VerticalAlignment.Center;
                    var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                    DockPanel.SetDock(buttons, Dock.Right);
                    row.Children.Add(buttons);
                    row.Children.Add(text);
                    list.Children.Add(new Border { Child = row, BorderBrush = Ui.Br("#34353C"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 2, 0, 4) });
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
                    if (defs.Count >= CustomSensors.MaxDefinitions) { state.Text = "Up to " + CustomSensors.MaxDefinitions + " custom sensors."; state.Foreground = Ui.Warn; return; }
                    defs.Add(d);
                }
                changed();
                // Shown at once in the open runs (ticked on the Sensors page).
                ws.RefreshCustom(new[] { d.Id });
                state.Text = (i >= 0 ? "Updated " : "Added ") + d.Name + " (" + d.Id + "). Open runs show it now; it is computed for every run you open.";
                state.Foreground = Ui.Good;
            };
            clear.Click += (s, a) => { name.Text = ""; unit.Text = ""; expr.Text = ""; state.Text = ""; };
            show();

            return Ui.Card(Ui.Stack(
                Ui.Title("Custom sensors"),
                Ui.Note("Sums, differences, ratios and products of sensors, such as CPU + GPU power or clock per watt. They are computed when a run is opened (no reading where an input has none or on a division by zero) and show in the graphs, the values table and comparisons like any sensor, with the same id in every run. Saved at once; recordings are not changed."),
                list,
                Ui.Section("New custom sensor"),
                Ui.Row("Name", name, new TextBlock { Text = "Unit", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) }, unit,
                    new TextBlock { Text = "(W, MHz/W, °C …)", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center }),
                Ui.Row("Sensor", search, picker, insert),
                Ui.Row("Operators", ops),
                expr,
                state,
                Ui.Buttons(add, clear)));
        }
    }
}
