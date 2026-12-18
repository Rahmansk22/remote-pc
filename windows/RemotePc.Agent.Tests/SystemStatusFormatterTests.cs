using Microsoft.VisualStudio.TestTools.UnitTesting;
using RemotePc.Agent.Services;

namespace RemotePc.Agent.Tests;

[TestClass]
public sealed class SystemStatusFormatterTests
{
    [DataTestMethod]
    [DataRow(0, "0%")]
    [DataRow(76, "76%")]
    [DataRow(100, "100%")]
    public void FormatBattery_FormatsValidPercentages(int percentage, string expected)
    {
        Assert.AreEqual(expected, SystemStatusFormatter.FormatBattery(percentage));
    }

    [DataTestMethod]
    [DataRow(-1)]
    [DataRow(101)]
    public void FormatBattery_RejectsOutOfRangePercentages(int percentage)
    {
        Assert.AreEqual("Not available", SystemStatusFormatter.FormatBattery(percentage));
    }

    [TestMethod]
    public void FormatBattery_ReportsUnknownBattery()
    {
        Assert.AreEqual("Not available", SystemStatusFormatter.FormatBattery(null));
    }
}
