using System;
using System.IO;
using System.Text;
using System.Windows;
using MetricLens.Data;
using Microsoft.Win32;

namespace MetricLens.Viewer
{
    // Copying and saving the result columns and the range table (the text itself is made by Core's ResultTable).
    public static class Export
    {
        public static void Copy(Workspace ws, ResultTable t, bool markdown)
        {
            if (t == null || t.Rows.Count == 0) { ws.Say(Loc.T("Nothing to copy: open a recording first.")); return; }
            try
            {
                Clipboard.SetText(markdown ? t.ToMarkdown() : t.ToText());
                ws.Say(markdown ? Loc.F("{0} copied as Markdown.", t.Title.Length > 0 ? t.Title : Loc.T("The table")) : Loc.F("{0} copied as text.", t.Title.Length > 0 ? t.Title : Loc.T("The table")));
            }
            catch (Exception ex) { ws.Say(Loc.F("Not copied: {0}", ex.Message)); }
        }

        // A save dialog, then the CSV in UTF-8 with a byte order mark (so Excel shows °C and the labels right).
        public static void SaveCsv(Workspace ws, ResultTable t, string name)
        {
            if (t == null || t.Rows.Count == 0) { ws.Say(Loc.T("Nothing to save: open a recording first.")); return; }
            var dlg = new SaveFileDialog { Filter = Loc.T("CSV file (*.csv)|*.csv"), FileName = name + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm") + ".csv" };
            if (dlg.ShowDialog(Application.Current.MainWindow) != true) return;
            try
            {
                File.WriteAllText(dlg.FileName, t.ToCsv(), new UTF8Encoding(true));
                ws.Say(Loc.F("Saved {0}.", Path.GetFileName(dlg.FileName)));
            }
            catch (Exception ex) { ws.Say(Loc.F("Not saved: {0}", ex.Message)); }
        }
    }
}
