using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MetricLens.Data;
using Microsoft.Win32;

namespace MetricLens.Viewer
{
    // "Notes and score…": a small window to give a run a label ("CO -20"), tags, a note and its benchmark score. Opened
    // from the Recordings right-click menu, the Compare header and Home's latest benchmark. Saved next to the recording
    // (RunMeta side file); the recording itself is never changed.
    public sealed class NotesWindow : Window
    {
        readonly TextBox _label = new TextBox { MaxLength = RunMeta.MaxLabel, Margin = new Thickness(0, 2, 0, 8) };
        readonly TextBox _tags = new TextBox { Margin = new Thickness(0, 2, 0, 8) };
        readonly TextBox _note = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 110, MaxLength = RunMeta.MaxNote, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 2, 0, 8) };
        readonly TextBox _score = Ui.Number(110);
        readonly ComboBox _unit = new ComboBox { IsEditable = true, Width = 110, Margin = new Thickness(0, 2, 8, 2) };
        readonly TextBlock _source = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _perWatt = Ui.Status();
        readonly TextBlock _error = new TextBlock { Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        readonly string _path;
        readonly RunSummary _sum;
        readonly Workspace _ws;
        string _scoreSource;
        readonly bool _readOnly;

        NotesWindow(Window owner, Workspace ws, string path, string title, RunSummary sum, string readOnly = null)
        {
            Owner = owner;
            _ws = ws;
            _path = path;
            _sum = sum;
            _readOnly = readOnly != null;
            Title = Loc.T("Notes and score");
            Width = 580;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Ui.Page;

            var m = RunMetaCache.Load(path);
            _label.Text = m.Label;
            _tags.Text = RunSearch.TagsText(m.Tags);
            _note.Text = m.Note;
            _score.Text = m.Score.HasValue ? m.Score.Value.ToString("0.###", CultureInfo.CurrentCulture) : "";
            foreach (var u in new[] { "points", "pts", "FPS", "s", "ms" }) _unit.Items.Add(u);
            _unit.Text = m.ScoreUnit;
            _scoreSource = m.ScoreSource;
            ShowSource();

            _label.ToolTip = Loc.T("A short name shown with the run everywhere, for example 'CO -20' or 'New paste'.");
            _tags.ToolTip = Loc.T("Words to find and group runs by, separated by commas: 'undervolt, fans turbo'. Search for #tag on the Recordings page.");
            _note.ToolTip = Loc.T("Anything worth remembering: room temperature, side panel, driver version.");
            _score.ToolTip = Loc.T("The benchmark's own result, as it showed it (points, FPS).");
            _score.TextChanged += (s, a) => { _scoreSource = "manual"; ShowSource(); ShowPerWatt(); };
            ShowPerWatt();

            var import = Ui.Button(Loc.T("Import from file…"), Loc.T("Read the score from a 3DMark result (.3dmark-result or exported .xml) or a Cinebench console log (a line 'CB 1234.56')."));
            import.Click += (s, a) => Import();
            var clear = Ui.Button(Loc.T("Clear score"));
            clear.Click += (s, a) => { _score.Text = ""; _unit.Text = ""; _scoreSource = ""; ShowSource(); };
            var save = Ui.Primary(Ui.Button(Loc.T("Save")));
            var cancel = Ui.Button(Loc.T("Cancel"));
            save.IsDefault = false;
            cancel.IsCancel = true;
            save.Click += (s, a) => Save();
            PreviewKeyDown += (s, a) =>
            {
                // Ctrl+Enter saves (Enter makes a new line in the note).
                if (a.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { a.Handled = true; Save(); }
            };

            var scoreRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            scoreRow.Children.Add(_score);
            scoreRow.Children.Add(_unit);
            scoreRow.Children.Add(import);
            scoreRow.Children.Add(new Border { Width = 6 });
            scoreRow.Children.Add(clear);

            var body = new StackPanel { Margin = new Thickness(18, 12, 18, 16) };
            body.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path });
            body.Children.Add(Ui.Note(Loc.F("Saved next to the recording ({0}); the recording itself is not changed.", Path.GetFileName(RunMeta.PathFor(path)))));
            body.Children.Add(Label(Loc.T("Label")));
            body.Children.Add(_label);
            body.Children.Add(Label(Loc.T("Tags (comma separated)")));
            body.Children.Add(_tags);
            body.Children.Add(Label(Loc.T("Note")));
            body.Children.Add(_note);
            body.Children.Add(Label(Loc.T("Score and unit")));
            body.Children.Add(scoreRow);
            body.Children.Add(_source);
            body.Children.Add(_perWatt);
            body.Children.Add(_error);
            if (readOnly != null)
            {
                // Shown, not changed: the folder could let the user's own programs redirect what the elevated viewer writes.
                foreach (var tb in new[] { _label, _tags, _note, _score }) tb.IsReadOnly = true;
                _unit.IsEnabled = false;
                import.IsEnabled = clear.IsEnabled = save.IsEnabled = false;
                _error.Text = readOnly;
                cancel.Content = Loc.T("Close");
            }
            body.Children.Add(Ui.Buttons(save, cancel));
            Content = Chrome.Frame(this, Loc.T("Notes and score"), null, false, body);
            Loaded += (s, a) => { _label.Focus(); _label.SelectAll(); };
        }

        static TextBlock Label(string text)
        {
            return new TextBlock { Text = text, Foreground = Ui.Muted, FontSize = 14 };
        }

        void ShowSource()
        {
            string src = _scoreSource ?? "";
            _source.Text = src.Length == 0 || src == "manual" ? "" : Loc.F("Imported from {0}.", src == ScoreImport.Source3DMark ? Loc.T("3DMark's result file") : src == ScoreImport.SourceCinebench ? Loc.T("a Cinebench log") : src == ScoreImport.SourcePresentMon ? Loc.T("PresentMon's frame times (average FPS)") : src);
        }

        // The typed score (Scores.ParseScore: one '.' or ',' is the decimal mark in any language). False with why when it
        // cannot be read for sure.
        bool TryScore(out double? score, out string why)
        {
            score = null;
            why = null;
            double v;
            switch (Scores.ParseScore(_score.Text, CultureInfo.CurrentCulture, out v))
            {
                case Scores.ParseResult.Empty: return true;
                case Scores.ParseResult.Ok: score = v; return true;
                case Scores.ParseResult.Ambiguous:
                    why = Loc.T("The score could be read two ways. Write it without thousands separators, with one '.' or ',' for decimals: 27980 or 12.5.");
                    return false;
                default:
                    why = Loc.T("The score must be a number.");
                    return false;
            }
        }

        bool TryScore(out double? score)
        {
            string why;
            return TryScore(out score, out why);
        }

        void ShowPerWatt()
        {
            double? score;
            double w = Scores.AveragePower(_sum);
            if (!TryScore(out score) || !score.HasValue || double.IsNaN(w)) { _perWatt.Text = double.IsNaN(w) && _sum != null ? Loc.T("No CPU or GPU power in this recording: no score per watt.") : ""; return; }
            _perWatt.Text = Loc.F("Score per watt: {0} {1} (CPU + GPU power averaged {2} W over the benchmark).", Scores.Format(Scores.PerWatt(score, _sum)), Scores.PerWattUnit(_unit.Text), Ui.Num(w));
        }

        void Import()
        {
            var dlg = new OpenFileDialog
            {
                Filter = Loc.T("Benchmark results (*.3dmark-result;*.xml;*.txt;*.log)|*.3dmark-result;*.xml;*.txt;*.log|All files|*.*"),
                InitialDirectory = ScoreImport.ThreeDMarkFolders().Count > 0 ? ScoreImport.ThreeDMarkFolders()[0] : ""
            };
            if (dlg.ShowDialog(this) != true) return;
            var r = ScoreImport.ReadAny(dlg.FileName);
            if (r == null) { _error.Text = Loc.F("No score found in {0}. MetricLens reads 3DMark results and Cinebench console logs.", Path.GetFileName(dlg.FileName)); return; }
            _error.Text = "";
            _score.Text = r.Score.ToString("0.###", CultureInfo.CurrentCulture);
            _unit.Text = r.Unit;
            _scoreSource = r.Source;
            ShowSource();
            ShowPerWatt();
        }

        void Save()
        {
            if (_readOnly) return;
            double? score;
            string why;
            if (!TryScore(out score, out why)) { _error.Text = why; return; }
            var m = new RunMeta
            {
                Label = _label.Text ?? "",
                Note = _note.Text ?? "",
                Tags = RunMeta.ParseTags(_tags.Text),
                Score = score,
                ScoreUnit = score.HasValue ? (_unit.Text ?? "") : "",
                ScoreSource = score.HasValue ? (string.IsNullOrEmpty(_scoreSource) ? "manual" : _scoreSource) : ""
            };
            try
            {
                RunMetaCache.Save(_ws, _path, m);
                DialogResult = true;
            }
            catch (Exception ex) { _error.Text = Loc.F("Not saved: {0}", ex.Message); }
        }

        // Opens the editor for a recording; true when something was saved.
        public static bool Edit(Window owner, Workspace ws, string recordingPath, string title, RunSummary sum)
        {
            if (string.IsNullOrEmpty(recordingPath) || !File.Exists(recordingPath))
            {
                if (ws != null) ws.Say(Loc.T("Notes can be added to recordings on this PC only (the file was not found)."));
                return false;
            }
            var settings = CollectorSettings.Load();
            if (!Library.InListedFolder(settings, recordingPath))
            {
                if (ws != null) ws.Say(Loc.T("Notes and scores can be added to MetricLens's own recordings only (in its recordings folders), not to logs opened from elsewhere."));
                return false;
            }
            // In a recordings folder the viewer may not write in (not made by MetricLens, or a link): shown read-only.
            string readOnly = Library.SideFilesProblem(settings, recordingPath);
            return new NotesWindow(owner, ws, recordingPath, title, sum, readOnly).ShowDialog() == true;
        }

        // For the UI pictures: the editor shown without waiting for it.
        public static Window ForShot(Window owner, Workspace ws, string recordingPath, string title, RunSummary sum)
        {
            return new NotesWindow(owner, ws, recordingPath, title, sum) { ShowActivated = false };
        }
    }
}
