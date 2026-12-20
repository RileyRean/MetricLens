using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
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
        // Set when the worker ended by an error, so Main returns 1 (the host itself stops without one).
        public static volatile bool Failed;

        public static int Main(string[] args)
        {
            Log.Init(MetricLens.Paths.CollectorLog);
            // The service writes as SYSTEM: only administrators and SYSTEM may change its folder (users may read it, and
            // nothing a user can write there decides what the service does). Without that it does not run.
            string unsafeWhy = DataFolder.Secure();
            if (unsafeWhy != null)
            {
                Log.Error("Collector not started: " + unsafeWhy);
                Console.Error.WriteLine(unsafeWhy);
                return 1;
            }
            // One collector at a time (service and console would write the same folder): a lock file in the admin-only data
            // folder, open without sharing for the life of the process. Not a named mutex: any user can create
            // Global\MetricLensCollector first (after "Pause recording" stopped the service) and keep the collector from
            // starting until the next restart of Windows. Taken after Secure, so the folder it is in is the locked one; a
            // second collector runs Secure before it finds the lock, which changes nothing in a folder that is already safe
            // (it opens items only to read and set permissions, which the lock's sharing does not block).
            FileStream single;
            try { single = new FileStream(Path.Combine(MetricLens.Paths.Root, "collector.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException)
            {
                Console.Error.WriteLine("Another MetricLens collector is already running.");
                Log.Warn("Not started: another collector is already running.");
                return 2;
            }
            catch (Exception ex)
            {
                Log.Error("Collector not started: the lock file could not be opened: " + ex.Message);
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
            using (single)
            {
                try
                {
                    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
                    builder.Services.AddWindowsService(o => o.ServiceName = ServiceName);
                    builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(15));
                    builder.Services.AddHostedService<Worker>();
                    builder.Build().Run();
                    return Failed ? 1 : 0;
                }
                catch (Exception ex)
                {
                    Log.Error("Collector failed: " + ex);
                    Console.Error.WriteLine(ex.Message);
                    return 1;
                }
            }
        }
    }

    public sealed class Worker : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stop)
        {
            await Task.Yield();
            // DataFolder.Secure ran in Main, before the lock file was taken.
            var engine = new CollectorEngine(s => new SensorHub(s), null)
            {
                AsService = WindowsServiceHelpers.IsWindowsService(),
                // Hardware errors from the System event log, on the event log's own thread (CollectorSettings.WatchWhea).
                OpenWhea = () => new EventLogWheaSource(),
                Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? ""
            };
            bool failed = false;
            try
            {
                engine.Start();
                if (!engine.AsService) Console.WriteLine("Collecting " + engine.Columns.Count + " sensors to " + engine.SessionPath + ". Press Ctrl+C to stop.");
                // On a monotonic clock: a wall clock set back would make the wait that much longer (FixedRate).
                var rate = new FixedRate(Environment.TickCount64);
                while (!stop.IsCancellationRequested)
                {
                    engine.Tick();
                    int wait = rate.NextWait(Environment.TickCount64, engine.IntervalMs);
                    try { await Task.Delay(wait, stop); } catch (TaskCanceledException) { break; }
                }
            }
            catch (Exception ex) { failed = true; Log.Error("Collector stopped by an error: " + ex); }
            finally
            {
                // Service stop and Windows shut down both end here: the files get their end line.
                try { engine.Dispose(); }
                // A stop asked for (Pause recording, sc stop, shut down) is never a failure, even when closing the files
                // failed: Windows' recovery must not start a service the user just stopped.
                catch (Exception ex) { failed |= !stop.IsCancellationRequested; Log.Error("Collector stop failed: " + ex); }
            }
            if (!failed) return;
            Program.Failed = true;
            Environment.ExitCode = 1;
            if (engine.AsService)
            {
                // A service that stops itself cleanly reports exit code 0 and Windows' recovery (sc failure) never restarts
                // it: end the process with a non-zero code instead, after the files got their end line above.
                Log.Error("Ending the service process with exit code 1 so Windows restarts it.");
                Environment.Exit(1);
            }
            // Console: the host stops and Main returns 1.
            throw new InvalidOperationException("The collector stopped by an error; see collector.log.");
        }
    }
}
