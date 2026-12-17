using System;
using System.Collections.Generic;
using System.Text;
using Xunit;

namespace MetricLens.Tests
{
    // The elevated viewer runs winget from the user's own WindowsApps folder only when it is App Installer's App Execution
    // Alias (IO_REPARSE_TAG_APPEXECLINK), never a plain winget.exe somebody put there.
    public class PawnIoTests
    {
        const string Pf = @"C:\Program Files";
        const string Package = "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe";
        const string App = "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe!winget";
        const string Target = @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.24.25200.0_x64__8wekyb3d8bbwe\winget.exe";

        // REPARSE_DATA_BUFFER: tag, data length, reserved, then version and NUL-separated UTF-16 strings.
        static byte[] Buffer(uint tag, uint version, params string[] strings)
        {
            var data = new List<byte>(BitConverter.GetBytes(version));
            foreach (var s in strings) { data.AddRange(Encoding.Unicode.GetBytes(s)); data.Add(0); data.Add(0); }
            var b = new List<byte>(BitConverter.GetBytes(tag));
            b.AddRange(BitConverter.GetBytes((ushort)data.Count));
            b.AddRange(new byte[2]);
            b.AddRange(data);
            return b.ToArray();
        }

        [Fact]
        public void ParsesAnAppExecLink()
        {
            // Windows writes a fourth string (the app type) after the target.
            var b = Buffer(0x8000001B, 3, Package, App, Target, "0");
            string p, a, t;
            Assert.True(PawnIo.ParseAppExecLink(b, b.Length, out p, out a, out t));
            Assert.Equal(Package, p);
            Assert.Equal(App, a);
            Assert.Equal(Target, t);
            Assert.True(PawnIo.IsAppInstallerWinget(p, t, Pf));
            // With three strings too.
            b = Buffer(0x8000001B, 3, Package, App, Target);
            Assert.True(PawnIo.ParseAppExecLink(b, b.Length, out p, out a, out t));
            Assert.Equal(Target, t);
        }

        [Fact]
        public void RefusesOtherBuffers()
        {
            string p, a, t;
            // A symbolic link (IO_REPARSE_TAG_SYMLINK) or another version.
            var b = Buffer(0xA000000C, 3, Package, App, Target);
            Assert.False(PawnIo.ParseAppExecLink(b, b.Length, out p, out a, out t));
            b = Buffer(0x8000001B, 2, Package, App, Target);
            Assert.False(PawnIo.ParseAppExecLink(b, b.Length, out p, out a, out t));
            // Too few strings, cut short, an empty target, a data length past the end, nothing at all.
            b = Buffer(0x8000001B, 3, Package, App);
            Assert.False(PawnIo.ParseAppExecLink(b, b.Length, out p, out a, out t));
            b = Buffer(0x8000001B, 3, Package, App, Target);
            Assert.False(PawnIo.ParseAppExecLink(b, b.Length - 2, out p, out a, out t));
            b = Buffer(0x8000001B, 3, Package, App, "");
            Assert.False(PawnIo.ParseAppExecLink(b, b.Length, out p, out a, out t));
            b = Buffer(0x8000001B, 3, Package, App, Target);
            b[4] = 0xFF; b[5] = 0xFF;
            Assert.False(PawnIo.ParseAppExecLink(b, b.Length, out p, out a, out t));
            Assert.False(PawnIo.ParseAppExecLink(new byte[0], 0, out p, out a, out t));
            Assert.False(PawnIo.ParseAppExecLink(null, 0, out p, out a, out t));
            // A plain file's first bytes (MZ header).
            b = new byte[64]; b[0] = (byte)'M'; b[1] = (byte)'Z';
            Assert.False(PawnIo.ParseAppExecLink(b, b.Length, out p, out a, out t));
        }

        [Theory]
        [InlineData("Evil.Package_8wekyb3d8bbwe", Target)]
        [InlineData("Microsoft.DesktopAppInstaller_1234567890abc", Target)]
        [InlineData(Package, @"C:\Users\me\AppData\Local\Temp\winget.exe")]
        [InlineData(Package, @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.0_x64__8wekyb3d8bbwe\other.exe")]
        [InlineData(Package, @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.0_x64__8wekyb3d8bbwe\..\..\..\Users\me\winget.exe")]
        [InlineData(Package, @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_..\Users\winget.exe")]
        [InlineData(Package, @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.0_x64__8wekyb3d8bbwe\sub\winget.exe")]
        [InlineData(Package, @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.0_x64__evilpublisher\winget.exe")]
        [InlineData(Package, @"D:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.0_x64__8wekyb3d8bbwe\winget.exe")]
        [InlineData(Package, @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_\winget.exe")]
        [InlineData(Package, @"\\server\share\Microsoft.DesktopAppInstaller_1.0_x64__8wekyb3d8bbwe\winget.exe")]
        [InlineData("", Target)]
        public void RefusesOtherTargets(string package, string target)
        {
            Assert.False(PawnIo.IsAppInstallerWinget(package, target, Pf));
        }

        [Fact]
        public void ProgramFilesWithATrailingBackslashAndAnyCase()
        {
            Assert.True(PawnIo.IsAppInstallerWinget(Package.ToLowerInvariant(), Target.ToUpperInvariant(), Pf + @"\"));
        }
    }
}
