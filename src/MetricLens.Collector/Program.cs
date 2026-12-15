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
                Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? ""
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
    }
}
