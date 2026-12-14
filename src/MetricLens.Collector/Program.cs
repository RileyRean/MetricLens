using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using MetricLens.Collector;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;

namespace MetricLens.CollectorHost
{
    // MetricLens.Collector.exe
    //   as the Windows service "MetricLens" (installed by the viewer, or: sc.exe create MetricLens binPath= "...\MetricLens.Collector.exe" start= auto)
    //   started by hand (not as a service) it runs in its console window until Ctrl+C, for testing
    public static class Program
    {
        public const string ServiceName = "MetricLens";

        public static int Main(string[] args)
        {
            Log.Init(MetricLens.Paths.CollectorLog);
            // One collector at a time (service and console would write the same folder).
            using (var single = new Mutex(false, @"Global\MetricLensCollector"))
            {
                bool mine;
                try { mine = single.WaitOne(0); } catch (AbandonedMutexException) { mine = true; }
                if (!mine)
                {
                    Console.Error.WriteLine("Another MetricLens collector is already running.");
                    Log.Warn("Not started: another collector is already running.");
                    return 2;
                }
                try
                {
                    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
                    builder.Services.AddWindowsService(o => o.ServiceName = ServiceName);
                    builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(15));
                    builder.Services.AddHostedService<Worker>();
                    builder.Build().Run();
                    return 0;
                }
                catch (Exception ex)
                {
                    Log.Error("Collector failed: " + ex);
                    Console.Error.WriteLine(ex.Message);
                    return 1;
                }
                finally { try { single.ReleaseMutex(); } catch { } }
            }
        }
    }

    public sealed class Worker : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stop)
        {
            await Task.Yield();
            SecureFolder();
            var engine = new CollectorEngine(s => new SensorHub(s), null)
            {
                AsService = WindowsServiceHelpers.IsWindowsService(),
                Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "",
                PrepareFolder = PrepareRecordingsFolder
            };
            try
            {
                engine.Start();
                if (!engine.AsService) Console.WriteLine("Collecting " + engine.Columns.Count + " sensors to " + engine.SessionPath + ". Press Ctrl+C to stop.");
                var next = DateTime.UtcNow;
                while (!stop.IsCancellationRequested)
                {
                    engine.Tick();
                    // Fixed rate: the next poll is due one interval after the last one was due, not after it finished.
                    next = next.AddMilliseconds(engine.IntervalMs);
                    var wait = next - DateTime.UtcNow;
                    if (wait < TimeSpan.Zero) { next = DateTime.UtcNow; wait = TimeSpan.Zero; }
                    try { await Task.Delay(wait, stop); } catch (TaskCanceledException) { break; }
                }
            }
            catch (Exception ex) { Log.Error("Collector stopped by an error: " + ex); throw; }
            finally
            {
                // Service stop and Windows shut down both end here: the files get their end line.
                engine.Dispose();
            }
        }

        static readonly InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        static readonly SecurityIdentifier Admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        static readonly SecurityIdentifier LocalSystem = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        static readonly SecurityIdentifier Users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        const int GenericAll = 0x10000000;

        // Administrators and SYSTEM may change everything, users may read; not inherited from the folder above.
        static DirectorySecurity AdminOnly()
        {
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(new FileSystemAccessRule(LocalSystem, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, Inherit, PropagationFlags.None, AccessControlType.Allow));
            return sec;
        }

        // The service writes as SYSTEM. Its folder: administrators and SYSTEM may change it, users may read it, and users
        // may drop requests (markers, captures) into the commands folder. Settings stay admin-only, so nobody without
        // administrator rights can change what the service does.
        static void SecureFolder()
        {
            try
            {
                string root = MetricLens.Paths.Root;
                Directory.CreateDirectory(root);
                Directory.CreateDirectory(MetricLens.Paths.Commands);
                new DirectoryInfo(root).SetAccessControl(AdminOnly());

                var cmd = new DirectoryInfo(MetricLens.Paths.Commands).GetAccessControl();
                cmd.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.CreateFiles | FileSystemRights.Write, Inherit, PropagationFlags.None, AccessControlType.Allow));
                new DirectoryInfo(MetricLens.Paths.Commands).SetAccessControl(cmd);
            }
            catch (Exception ex) { Log.Warn("Folder permissions not set: " + ex.Message); }
        }

        // CollectorEngine.PrepareFolder for a chosen recordings folder. The service creates, appends to and deletes files
        // there as SYSTEM, so no user may be able to put a link in its way: no folder on the path is a link, no user may
        // rename or delete a folder above it (and put a junction in its place), and the folder itself is owned by
        // Administrators with an ACL like the data folder's. A folder a user made is refused: they could have put anything
        // inside before it was protected. Returns null when the folder may be used, else a short reason.
        static string PrepareRecordingsFolder(string baseDir)
        {
            try
            {
                string full = Path.GetFullPath(baseDir).TrimEnd('\\');
                string root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root) || full.Length <= root.TrimEnd('\\').Length) return "Choose a folder, not the root of a drive.";
                // The drive root first, the recordings folder last.
                var chain = new List<string>();
                for (var d = new DirectoryInfo(full); d != null; d = d.Parent) chain.Insert(0, d.FullName);

                string why = CheckPath(chain);
                if (why != null) return why;
                if (Directory.Exists(full))
                {
                    var owner = new DirectoryInfo(full).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                    if (owner == null || !(owner.Equals(Admins) || owner.Equals(LocalSystem)))
                        return "Choose a new folder: MetricLens creates it and protects it, or one created by an administrator.";
                }
                else
                {
                    Directory.CreateDirectory(full);
                    // Folders above it that were missing were made just now with their parents' permissions: check them too.
                    why = CheckPath(chain);
                    if (why != null) return why;
                }

                var sec = AdminOnly();
                sec.SetOwner(Admins);
                new DirectoryInfo(full).SetAccessControl(sec);
                foreach (var sub in new[] { MetricLens.Paths.SessionsIn(full), MetricLens.Paths.CapturesIn(full), MetricLens.Paths.KeptIn(full) })
                {
                    Directory.CreateDirectory(sub);
                    var info = new DirectoryInfo(sub);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return sub + " is a link to another place.";
                    // Only what it inherits from the folder, owned by Administrators (a user may have made it before).
                    var own = info.GetAccessControl();
                    foreach (FileSystemAccessRule r in own.GetAccessRules(true, false, typeof(SecurityIdentifier))) own.RemoveAccessRuleSpecific(r);
                    own.SetAccessRuleProtection(false, false);
                    own.SetOwner(Admins);
                    info.SetAccessControl(own);
                }
                return null;
            }
            catch (Exception ex) { return "Its permissions could not be checked or set (" + ex.Message + ")."; }
        }

        // The folders from the drive root down: none may be a link, and below the root no user may rename or delete one.
        static string CheckPath(List<string> chain)
        {
            for (int i = 0; i < chain.Count; i++)
            {
                var d = new DirectoryInfo(chain[i]);
                // Nothing below a missing folder exists either.
                if (!d.Exists) break;
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return d.FullName + " is a link to another place.";
                if (i == 0) continue;
                // The recordings folder's own permissions are replaced; those of the folders above it are not.
                bool above = i < chain.Count - 1;
                // An owner may always change a folder's permissions, so a folder above the recordings folder must be owned by
                // the system or administrators. This refuses folders in a user profile (Documents, Desktop, ...): a program
                // running as that user could rename them and put a link in their place.
                if (above && !TrustedOwner(d))
                    return d.FullName + " belongs to a user, who could rename it. Choose a folder outside user profiles, such as D:\\MetricLens.";
                if ((above && NonAdminMay(d, FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership))
                    || NonAdminMay(new DirectoryInfo(chain[i - 1]), FileSystemRights.DeleteSubdirectoriesAndFiles))
                    return "Users may rename or delete " + d.FullName + ". Choose a folder only administrators can change, such as D:\\MetricLens.";
            }
            return null;
        }

        // NT SERVICE\TrustedInstaller owns Windows' own folders.
        static readonly SecurityIdentifier TrustedInstaller = new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

        static bool Trusted(SecurityIdentifier sid)
        {
            return sid != null && (sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.Equals(TrustedInstaller));
        }

        static bool TrustedOwner(DirectoryInfo d)
        {
            return Trusted(d.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier);
        }

        // Whether an Allow entry that applies to the folder itself gives one of the rights to anyone but administrators,
        // SYSTEM and TrustedInstaller (any user or group, not only the well-known ones).
        static bool NonAdminMay(DirectoryInfo d, FileSystemRights rights)
        {
            var rules = d.GetAccessControl(AccessControlSections.Access).GetAccessRules(true, true, typeof(SecurityIdentifier));
            foreach (FileSystemAccessRule r in rules)
            {
                if (r.AccessControlType != AccessControlType.Allow || (r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                var sid = r.IdentityReference as SecurityIdentifier;
                // CREATOR OWNER only stands for the creator in entries passed on to new folders (inherit-only, skipped above).
                if (Trusted(sid) || (sid != null && sid.IsWellKnown(WellKnownSidType.CreatorOwnerSid))) continue;
                int mask = (int)r.FileSystemRights;
                if ((mask & GenericAll) != 0 || (mask & (int)rights) != 0) return true;
            }
            return false;
        }
    }
}
