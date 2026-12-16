using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using MetricLens.Collector;
using Xunit;

namespace MetricLens.Tests
{
    // The data folder, the commands folder and the permission checks the SYSTEM service relies on. The permission tests
    // need Windows (and administrator rights, which the Windows CI has); elsewhere they return at once.
    [Collection("data folder")]
    public class SecurityTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "metriclens-sec-" + Guid.NewGuid().ToString("N"));
        readonly string _other = Path.Combine(Path.GetTempPath(), "metriclens-other-" + Guid.NewGuid().ToString("N"));

        public SecurityTests()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", _dir);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("METRICLENS_DATA", null);
            foreach (var d in new[] { _dir, _other })
            {
                try { Directory.Delete(d, true); } catch { }
                try { foreach (var aside in Directory.GetDirectories(Path.GetDirectoryName(d), Path.GetFileName(d) + ".untrusted-*")) Directory.Delete(aside, true); } catch { }
            }
        }

        [Fact]
        public void CommandsAreReadBoundedAndAlwaysDeleted()
        {
            Directory.CreateDirectory(Paths.Commands);
            CollectorCommand.Send(CollectorCommand.Marker, "hello");
            string big = Path.Combine(Paths.Commands, "0-big.json");
            File.WriteAllText(big, "{\"Command\":\"marker\",\"Text\":\"" + new string('x', 8000) + "\"}");
            string ro = Path.Combine(Paths.Commands, "1-ro.json");
            File.WriteAllText(ro, "{\"Command\":\"marker\",\"Text\":\"read-only\"}");
            File.SetAttributes(ro, FileAttributes.ReadOnly);

            var got = CollectorCommand.Take(10);

            Assert.Equal(2, got.Count);
            Assert.Equal("read-only", got[0].Text);
            Assert.Equal("hello", got[1].Text);
            Assert.Empty(Directory.GetFiles(Paths.Commands));
        }

        [Fact]
        public void DataFolderIsCreatedLocked()
        {
            if (!OperatingSystem.IsWindows()) return;
            Assert.Null(DataFolder.Secure());
            Assert.True(Directory.Exists(Paths.Commands));
            Assert.Null(WinAcl.ItemProblem(_dir));
            using (var h = WinAcl.Open(_dir, false))
            {
                var sd = WinAcl.Read(h);
                Assert.True(WinAcl.Protected(sd));
                Assert.Equal(WinAcl.Sids.Admins, sd.Owner);
            }
        }

        [Fact]
        public void DataFolderThatIsALinkIsMovedAsideAndItsTargetLeftAlone()
        {
            if (!OperatingSystem.IsWindows()) return;
            Directory.CreateDirectory(_other);
            File.WriteAllText(Path.Combine(_other, "keep.txt"), "x");
            try { Directory.CreateSymbolicLink(_dir, _other); }
            catch (Exception) { return; } // no right to make links here

            Assert.Null(DataFolder.Secure());

            using (var h = WinAcl.Open(_dir, false)) Assert.False(WinAcl.IsLink(h));
            Assert.True(File.Exists(Path.Combine(_other, "keep.txt")));
            Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(_dir), Path.GetFileName(_dir) + ".untrusted-*"));
        }

        [Fact]
        public void LinksAndOpenFoldersInsideTheDataFolderAreRemovedOrLocked()
        {
            if (!OperatingSystem.IsWindows()) return;
            Assert.Null(DataFolder.Secure());
            Directory.CreateDirectory(_other);
            File.WriteAllText(Path.Combine(_other, "keep.txt"), "x");
            string link = Path.Combine(_dir, "sessions-link");
            bool linked = true;
            try { Directory.CreateSymbolicLink(link, _other); } catch (Exception) { linked = false; }
            string open = Path.Combine(_dir, "open");
            var sec = new DirectorySecurity();
            sec.AddAccessRule(new FileSystemAccessRule(WinAcl.Sids.Users, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(open).Create(sec);

            Assert.Null(DataFolder.Secure());

            if (linked) Assert.False(Directory.Exists(link) || File.Exists(link));
            Assert.True(File.Exists(Path.Combine(_other, "keep.txt")));
            // Other users could change it, so whatever is inside may come from anyone: moved aside, not taken over.
            Assert.False(Directory.Exists(open));
            Assert.Single(Directory.GetDirectories(_dir, "open.untrusted-*"));
            Assert.True(Directory.Exists(Paths.Commands));
        }

        [Fact]
        public void DataFolderOpenToUsersIsReplaced()
        {
            if (!OperatingSystem.IsWindows()) return;
            var sec = new DirectorySecurity();
            sec.AddAccessRule(new FileSystemAccessRule(WinAcl.Sids.Users, FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(_dir).Create(sec);
            File.WriteAllText(Path.Combine(_dir, "settings.json"), "{}");

            Assert.Null(DataFolder.Secure());

            Assert.Null(WinAcl.ItemProblem(_dir));
            Assert.False(File.Exists(Path.Combine(_dir, "settings.json")));
            Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(_dir), Path.GetFileName(_dir) + ".untrusted-*"));
        }

        [Fact]
        public void ProgramFolderInAUserProfileIsRefused()
        {
            if (!OperatingSystem.IsWindows()) return;
            // The temporary folder lies in the user's profile, which that user owns and may change.
            Directory.CreateDirectory(_other);
            Assert.NotNull(WinAcl.WhoMayChange(_other));
        }

        [Fact]
        public void UntrustedFindsOtherAccountsThatMayChange()
        {
            if (!OperatingSystem.IsWindows()) return;
            var authenticated = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
            const int Modify = 0x1301BF, ReadExecute = 0x1200A9, FullControl = 0x1F01FF;

            Assert.Null(WinAcl.Untrusted(Acl(Ace(WinAcl.Sids.Admins, FullControl, AceFlags.None), Ace(WinAcl.Sids.Users, ReadExecute, AceFlags.None)), WinAcl.Changing, false));
            Assert.NotNull(WinAcl.Untrusted(Acl(Ace(authenticated, Modify, AceFlags.None)), WinAcl.Changing, false));
            // CREATOR OWNER passed on to new items only: ignored.
            Assert.Null(WinAcl.Untrusted(Acl(Ace(WinAcl.Sids.CreatorOwner, FullControl, AceFlags.InheritOnly | AceFlags.ContainerInherit)), WinAcl.Changing, false));
            // A drive root as Windows formats it: users may add folders, and get Modify on what they add (inherit-only).
            var root = Acl(Ace(authenticated, 0x4, AceFlags.None), Ace(authenticated, Modify, AceFlags.InheritOnly | AceFlags.ContainerInherit | AceFlags.ObjectInherit));
            Assert.Null(WinAcl.Untrusted(root, WinAcl.ParentTakeover, true));
            // A drive that gives everyone full control: refused.
            Assert.NotNull(WinAcl.Untrusted(Acl(Ace(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FullControl, AceFlags.ContainerInherit | AceFlags.ObjectInherit)), WinAcl.ParentTakeover, true));
            // The administrator's own account is not trusted: its programs without administrator rights have it too.
            var me = WindowsIdentity.GetCurrent().User;
            Assert.NotNull(WinAcl.Untrusted(Acl(Ace(me, FullControl, AceFlags.None)), WinAcl.Changing, false));
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        static CommonAce Ace(SecurityIdentifier sid, int mask, AceFlags flags)
        {
            return new CommonAce(flags, AceQualifier.AccessAllowed, mask, sid, false, null);
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        static RawAcl Acl(params CommonAce[] aces)
        {
            var acl = new RawAcl(GenericAcl.AclRevision, aces.Length);
            for (int i = 0; i < aces.Length; i++) acl.InsertAce(i, aces[i]);
            return acl;
        }
    }
}
