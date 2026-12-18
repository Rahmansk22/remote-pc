using Microsoft.VisualStudio.TestTools.UnitTesting;
using RemotePc.Agent.Services;

namespace RemotePc.Agent.Tests;

[TestClass]
public sealed class StartupSettingsTests
{
    [TestMethod]
    public void BuildCommandLine_QuotesExecutableAndStartsMinimized()
    {
        Assert.AreEqual(
            "\"C:\\Program Files\\Remote PC Control\\RemotePc.Agent.exe\" --minimized",
            StartupSettings.BuildCommandLine("C:\\Program Files\\Remote PC Control\\RemotePc.Agent.exe"));
    }
}
