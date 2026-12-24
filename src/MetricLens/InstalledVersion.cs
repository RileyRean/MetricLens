using System;
using Microsoft.Win32;

namespace MetricLens.Viewer
{
    // After an in-app update of a copy that MetricLens-Setup.exe installed, Windows' "Installed apps" would keep showing the
    // installer's version. The key is AppId in installer/MetricLens.iss plus Inno Setup's "_is1". As RogControl's starter does.
    static class InstalledVersion
    {
        const string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MetricLens_is1";

        public static void Update()
        {
            try
            {
                using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = hk.OpenSubKey(Key, true))
                {
                    string at = k == null ? null : k.GetValue("InstallLocation") as string;
                    if (string.IsNullOrEmpty(at) || !Paths.SameFolder(at, AppContext.BaseDirectory)) return;
                    var v = Updater.Current;
                    string text = v.ToString(4);
                    if (text == "0.0.0.0" || text == k.GetValue("DisplayVersion") as string) return;
                    k.SetValue("DisplayVersion", text);
                    k.SetValue("MajorVersion", v.Major, RegistryValueKind.DWord);
                    k.SetValue("MinorVersion", v.Minor, RegistryValueKind.DWord);
                    k.SetValue("VersionMajor", v.Major, RegistryValueKind.DWord);
                    k.SetValue("VersionMinor", v.Minor, RegistryValueKind.DWord);
                    Log.Info("Version in Installed apps set to " + text);
                }
            }
            catch (Exception ex) { Log.Warn("Version in Installed apps not updated: " + ex.Message); }
        }
    }
}
