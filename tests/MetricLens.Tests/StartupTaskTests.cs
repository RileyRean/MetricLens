using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace MetricLens.Tests
{
    public class StartupTaskTests
    {
        static readonly XNamespace T = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";

        [Fact]
        public void StartsThisProgramForThisUserOnlyWithItsHighestRights()
        {
            var x = XDocument.Parse(StartupTaskXml.Build(@"C:\Program Files\MetricLens\MetricLens.exe", Sid, "--autostart"));
            Assert.Equal(@"C:\Program Files\MetricLens\MetricLens.exe", x.Descendants(T + "Command").Single().Value);
            Assert.Equal("--autostart", x.Descendants(T + "Arguments").Single().Value);
            // The trigger and the principal name the user: otherwise anybody's sign-in would start it.
            Assert.Equal(Sid, x.Descendants(T + "LogonTrigger").Single().Element(T + "UserId").Value);
            Assert.Equal(Sid, x.Descendants(T + "Principal").Single().Element(T + "UserId").Value);
            Assert.Equal("HighestAvailable", x.Descendants(T + "RunLevel").Single().Value);
            Assert.Equal("4", x.Descendants(T + "Priority").Single().Value);
            Assert.Equal("IgnoreNew", x.Descendants(T + "MultipleInstancesPolicy").Single().Value);
            // Nobody starts it by hand (the user's own programs would get administrator rights without a prompt).
            Assert.Equal("false", x.Descendants(T + "AllowStartOnDemand").Single().Value);
            Assert.Equal("D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;" + Sid + ")", x.Descendants(T + "SecurityDescriptor").Single().Value);
        }

        [Fact]
        public void AFolderNameCannotAddToTheTask()
        {
            // A path with XML in it stays one path.
            string exe = @"C:\Tools & Co\<Exec><Command>calc</Command></Exec>\MetricLens.exe";
            var x = XDocument.Parse(StartupTaskXml.Build(exe, Sid, "--autostart"));
            Assert.Single(x.Descendants(T + "Exec"));
            Assert.Equal(exe, x.Descendants(T + "Command").Single().Value);
        }
    }
}
