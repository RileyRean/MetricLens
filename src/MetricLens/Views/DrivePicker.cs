using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace MetricLens.Viewer
{
    // Where recordings go: the standard folder, or a "MetricLens" folder directly on another local drive. Only these are
    // offered because the collector runs with full system rights: a folder directly on a drive root can be created locked
    // (only administrators may change it), so no other program can point the collector at other files through it.
    public sealed class DrivePicker : ComboBox
    {
        public const string FolderName = "MetricLens";
        public event Action Changed;

        public DrivePicker(string current)
        {
            // A subclass does not get the implicit ComboBox style of App.xaml (styles are found by exact type): without
            // this it drew Windows' light grey box with the dark theme's light text, which looked disabled.
            SetResourceReference(StyleProperty, typeof(ComboBox));
            MinWidth = 420;
            Items.Add(new ComboBoxItem { Content = Loc.F("Standard folder  ·  {0}", Paths.Root), Tag = "" });
            int sel = 0;
            foreach (var d in Drives())
            {
                string path = Path.Combine(d.RootDirectory.FullName, FolderName);
                string label = d.Name.TrimEnd('\\') + "  " + (string.IsNullOrEmpty(d.VolumeLabel) ? Loc.T("Local disk") : d.VolumeLabel)
                    + "  ·  " + Loc.F("{0} free", Size(d.AvailableFreeSpace)) + "  ·  " + path;
                Items.Add(new ComboBoxItem { Content = label, Tag = path });
                if (Paths.SameFolder(path, current ?? "")) sel = Items.Count - 1;
            }
            // A folder chosen earlier that is not on the list (another name, a drive that is not connected now).
            if (sel == 0 && !string.IsNullOrEmpty(current) && !Paths.SameFolder(current, Paths.Root))
            {
                Items.Add(new ComboBoxItem { Content = Loc.F("{0}  (chosen earlier)", current), Tag = current });
                sel = Items.Count - 1;
            }
            SelectedIndex = sel;
            // Nothing to choose: no other local NTFS drive. Shown as a dark, readable box that does not open.
            if (Items.Count < 2)
            {
                IsEnabled = false;
                ToolTip = Loc.T("The standard folder is the only choice: there is no other local NTFS drive.");
                ToolTipService.SetShowOnDisabled(this, true);
            }
            SelectionChanged += (s, a) => { var h = Changed; if (h != null) h(); };
        }

        // "" = the standard folder, else the full path.
        public string Value
        {
            get { var it = SelectedItem as ComboBoxItem; return it != null ? (it.Tag as string ?? "") : ""; }
        }

        // Local NTFS drives other than the one holding the standard folder.
        static DriveInfo[] Drives()
        {
            try
            {
                string system = Path.GetPathRoot(Paths.Root) ?? "";
                return DriveInfo.GetDrives().Where(d =>
                {
                    try { return d.IsReady && d.DriveType == DriveType.Fixed && d.DriveFormat == "NTFS" && !string.Equals(d.Name, system, StringComparison.OrdinalIgnoreCase); }
                    catch { return false; }
                }).ToArray();
            }
            catch { return new DriveInfo[0]; }
        }

        static string Size(long bytes)
        {
            double gb = bytes / 1024.0 / 1024 / 1024;
            return gb >= 1024 ? (gb / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " TB" : gb.ToString("0", CultureInfo.CurrentCulture) + " GB";
        }
    }
}
