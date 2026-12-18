using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RemotePc.Agent.Security;

namespace RemotePc.Agent.Tests;

[TestClass]
public sealed class RequestAuthenticatorTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    private static readonly byte[] Body = "{\"action\":\"GET_STATUS\"}"u8.ToArray();
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private const string DeviceId = "device-01";
    private const string RequestId = "8ac140ed3a974843b1f38d1bc97e6432";
    private const string Method = "POST";
    private const string Path = "/v1/commands";

    [TestMethod]
    public void TryValidate_AcceptsValidRequestOnce()
    {
        var authenticator = new RequestAuthenticator();
        var request = RequestAuthenticator.Sign(
            DeviceId, Method, Path, Now.ToUnixTimeSeconds(), RequestId, Key, Body);

        Assert.IsTrue(authenticator.TryValidate(request, Key, DeviceId, Body, Now, out var failure));
        Assert.AreEqual(RequestValidationFailure.None, failure);
        Assert.IsFalse(authenticator.TryValidate(request, Key, DeviceId, Body, Now, out failure));
        Assert.AreEqual(RequestValidationFailure.Replay, failure);
    }

    [TestMethod]
    public void TryValidate_RejectsBodyTampering()
    {
        var authenticator = new RequestAuthenticator();
        var request = RequestAuthenticator.Sign(
            DeviceId, Method, Path, Now.ToUnixTimeSeconds(), RequestId, Key, Body);
        var alteredBody = "{\"action\":\"RESTART\"}"u8.ToArray();

        Assert.IsFalse(authenticator.TryValidate(request, Key, DeviceId, alteredBody, Now, out var failure));
        Assert.AreEqual(RequestValidationFailure.InvalidBodyHash, failure);
    }

    [TestMethod]
    public void TryValidate_RejectsExpiredRequest()
    {
        var authenticator = new RequestAuthenticator();
        var request = RequestAuthenticator.Sign(
            DeviceId, Method, Path, Now.AddMinutes(-3).ToUnixTimeSeconds(), RequestId, Key, Body);

        Assert.IsFalse(authenticator.TryValidate(request, Key, DeviceId, Body, Now, out var failure));
        Assert.AreEqual(RequestValidationFailure.InvalidTimestamp, failure);
    }

    [TestMethod]
    public void TryValidate_RejectsRequestForDifferentDevice()
    {
        var authenticator = new RequestAuthenticator();
        var request = RequestAuthenticator.Sign(
            DeviceId, Method, Path, Now.ToUnixTimeSeconds(), RequestId, Key, Body);

        Assert.IsFalse(authenticator.TryValidate(request, Key, "another-device", Body, Now, out var failure));
        Assert.AreEqual(RequestValidationFailure.InvalidDevice, failure);
    }

    [TestMethod]
    public void TryValidate_AcceptsOnlyOneConcurrentUseOfRequestId()
    {
        var authenticator = new RequestAuthenticator();
        var request = RequestAuthenticator.Sign(
            DeviceId, Method, Path, Now.ToUnixTimeSeconds(), RequestId, Key, Body);
        var accepted = 0;

        Parallel.For(0, 20, iteration =>
        {
            if (authenticator.TryValidate(request, Key, DeviceId, Body, Now, out var failure))
            {
                Interlocked.Increment(ref accepted);
            }
        });

        Assert.AreEqual(1, accepted);
    }

    [TestMethod]
    public void TryValidate_AllowsOnlyIdenticalCommandRetry()
    {
        var authenticator = new RequestAuthenticator();
        var request = RequestAuthenticator.Sign(
            DeviceId, Method, Path, Now.ToUnixTimeSeconds(), RequestId, Key, Body);
        Assert.IsTrue(authenticator.TryValidate(
            request, Key, DeviceId, Body, Now, allowIdenticalReplay: true,
            out var wasReplay, out var failure));
        Assert.IsFalse(wasReplay);
        Assert.AreEqual(RequestValidationFailure.None, failure);

        var retry = RequestAuthenticator.Sign(
            DeviceId, Method, Path, Now.AddSeconds(1).ToUnixTimeSeconds(), RequestId, Key, Body);
        Assert.IsTrue(authenticator.TryValidate(
            retry, Key, DeviceId, Body, Now.AddSeconds(1), allowIdenticalReplay: true,
            out wasReplay, out failure));
        Assert.IsTrue(wasReplay);

        var changedBody = "{\"action\":\"RESTART_PC\"}"u8.ToArray();
        var changedRequest = RequestAuthenticator.Sign(
            DeviceId, Method, Path, Now.AddSeconds(2).ToUnixTimeSeconds(), RequestId, Key, changedBody);
        Assert.IsFalse(authenticator.TryValidate(
            changedRequest, Key, DeviceId, changedBody, Now.AddSeconds(2), allowIdenticalReplay: true,
            out wasReplay, out failure));
        Assert.IsFalse(wasReplay);
        Assert.AreEqual(RequestValidationFailure.Replay, failure);
    }

    [TestMethod]
    public void TryValidate_RejectsChangedSignature()
    {
        var authenticator = new RequestAuthenticator();
        var request = RequestAuthenticator.Sign(
            DeviceId, Method, Path, Now.ToUnixTimeSeconds(), RequestId, Key, Body);
        var tamperedRequest = request with { Signature = new string('0', 64) };

        Assert.IsFalse(authenticator.TryValidate(tamperedRequest, Key, DeviceId, Body, Now, out var failure));
        Assert.AreEqual(RequestValidationFailure.InvalidSignature, failure);
    }

    [TestMethod]
    public void Sign_MatchesAndroidCanonicalRequestVector()
    {
        var key = Enumerable.Range(0, 32).Select(value => (byte)value).ToArray();
        var request = RequestAuthenticator.Sign(
            "device-01",
            "POST",
            "/v1/status",
            1_700_000_000,
            "0123456789abcdef0123456789abcdef",
            key,
            []);

        Assert.AreEqual(
            "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855",
            request.BodySha256);
        Assert.AreEqual(
            "6E38A766D591C9BBB6DE42243D8F82F1BB4304CC3B99D499BC75690429E63CD5",
            request.Signature);
    }
}
