using System;
using System.Security;

namespace MetricLens
{
    // The Task Scheduler definition behind the viewer's "Start with Windows" (MetricLens.Viewer.StartupTask), here in Core so
    // the tests can check it. It starts the program at this user's sign-in only (UserId on both the trigger and the
    // principal: without it the trigger fires at anybody's sign-in), with the user's highest rights (the viewer needs
    // administrator), at normal priority (a task runs at 7, below normal, without Priority 4), never twice, never stopped, never on demand.
    public static class StartupTaskXml
    {
        public static string Sddl(string userSid) { return "D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;" + userSid + ")"; }

        public static string Build(string exe, string userSid, string args)
        {
            if (string.IsNullOrWhiteSpace(exe)) throw new ArgumentException("No program", nameof(exe));
            if (string.IsNullOrWhiteSpace(userSid)) throw new ArgumentException("No user", nameof(userSid));
            string user = SecurityElement.Escape(userSid);
            return "<?xml version='1.0' encoding='UTF-16'?>"
                + "<Task version='1.2' xmlns='http://schemas.microsoft.com/windows/2004/02/mit/task'>"
                + "<RegistrationInfo><Description>Starts the MetricLens viewer when you sign in (MetricLens, Settings, Startup).</Description>"
                // Only SYSTEM and Administrators may change or run it; the user may read it. The user's own programs
                // cannot start it, nor can anyone on demand: it only starts at the sign-in.
                + "<SecurityDescriptor>" + SecurityElement.Escape(Sddl(userSid)) + "</SecurityDescriptor></RegistrationInfo>"
                + "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + user + "</UserId></LogonTrigger></Triggers>"
                + "<Principals><Principal id='Author'><UserId>" + user + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>"
                + "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>"
                + "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"
                + "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority><AllowStartOnDemand>false</AllowStartOnDemand><Enabled>true</Enabled></Settings>"
                + "<Actions Context='Author'><Exec><Command>" + SecurityElement.Escape(exe) + "</Command><Arguments>" + SecurityElement.Escape(args ?? "") + "</Arguments></Exec></Actions></Task>";
        }
    }
}
