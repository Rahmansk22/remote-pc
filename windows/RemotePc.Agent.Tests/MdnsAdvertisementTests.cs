using System.Net;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RemotePc.Agent.Services;

namespace RemotePc.Agent.Tests;

[TestClass]
public sealed class MdnsAdvertisementTests
{
    private static readonly string Fingerprint = new string('A', 64);

    [TestMethod]
    public void MatchingServiceTypeQueryIsAccepted()
    {
        var advertisement = CreateAdvertisement();
        var query = BuildQuery("_remotepc._tcp.local", type: 12);

        Assert.IsTrue(advertisement.IsMatchingQuery(query));
    }

    [TestMethod]
    public void UnrelatedQueryIsIgnored()
    {
        var advertisement = CreateAdvertisement();
        var query = BuildQuery("_printer._tcp.local", type: 12);

        Assert.IsFalse(advertisement.IsMatchingQuery(query));
    }

    [TestMethod]
    public void ResponseAdvertisesCertificateAndFiveRecords()
    {
        var advertisement = CreateAdvertisement();
        var response = advertisement.BuildResponse();

        var answerCount = (response[6] << 8) | response[7];
        Assert.AreEqual(5, answerCount);

        var text = Encoding.ASCII.GetString(response);
        StringAssert.Contains(text, "_remotepc");
        StringAssert.Contains(text, $"cert={Fingerprint}");
        StringAssert.Contains(text, "name=STUDY-PC");
    }

    private static MdnsAdvertisement CreateAdvertisement() =>
        new(IPAddress.Parse("192.168.1.10"), "STUDY-PC", 47821, Fingerprint);

    private static byte[] BuildQuery(string name, ushort type)
    {
        using var stream = new MemoryStream();
        WriteUInt16(stream, 0);
        WriteUInt16(stream, 0);
        WriteUInt16(stream, 1);
        WriteUInt16(stream, 0);
        WriteUInt16(stream, 0);
        WriteUInt16(stream, 0);
        foreach (var label in name.Split('.'))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            stream.WriteByte((byte)bytes.Length);
            stream.Write(bytes);
        }

        stream.WriteByte(0);
        WriteUInt16(stream, type);
        WriteUInt16(stream, 1);
        return stream.ToArray();
    }

    private static void WriteUInt16(Stream stream, ushort value)
    {
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }
}
