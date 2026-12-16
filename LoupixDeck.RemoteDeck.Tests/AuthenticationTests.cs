using System.Net;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.RemoteDeck.Tests;

public sealed class AuthenticationTests : IDisposable
{
    private static readonly IPAddress Address = IPAddress.Parse("192.168.1.188");

    private readonly TempDir _dir = new();
    private readonly ManualTime _time = new();
    private readonly PairingCodes _codes;
    private readonly RemoteDeviceStore _store;
    private readonly RemoteDeckAuthenticator _authenticator;

    public AuthenticationTests()
    {
        _codes = new PairingCodes(_time);
        _store = new RemoteDeviceStore(StorePath);
        _authenticator = new RemoteDeckAuthenticator(_store, _codes, new AttemptLimiter(_time));
    }

    private string StorePath => _dir.File("remote-devices.json");

    public void Dispose() => _dir.Dispose();

    private static RemoteDeckMessage PairWith(string code, int major = 1) => new()
    {
        Type = "pair",
        Protocol = new ProtocolVersion(major, 0),
        Code = code,
        Client = new ClientInfo("Phone", "android", "0.1.0")
    };

    private static RemoteDeckMessage Hello(string id, string token) => new()
    {
        Type = "hello",
        Protocol = new ProtocolVersion(1, 0),
        Id = id,
        Token = token,
        Client = new ClientInfo("Phone", "android", "0.1.0")
    };

    private AuthResult Pair(string takeOver = null) =>
        _authenticator.Authenticate(PairWith(_codes.Issue(takeOver).Code), Address);

    [Fact]
    public void PairedDeviceAuthenticatesAfterReload()
    {
        AuthResult paired = Pair();

        Assert.Null(paired.Reason);
        Assert.DoesNotContain(paired.Token, File.ReadAllText(StorePath));
        RemoteDeviceStore reloaded = new(StorePath);
        Assert.Equal(_store.HostId, reloaded.HostId);
        Assert.Equal("Phone", reloaded.Authenticate(paired.Device.Id, paired.Token)?.Name);
        Assert.Null(reloaded.Authenticate(paired.Device.Id, paired.Token + "x"));
        Assert.Null(reloaded.Authenticate("unknown", paired.Token));
    }

    [Fact]
    public void RemovedDeviceCanBeTakenOver()
    {
        AuthResult first = Pair();
        _store.Remove(first.Device.Id);

        Assert.Equal("token-invalid", _authenticator.Authenticate(Hello(first.Device.Id, first.Token), Address).Reason);
        Assert.True(Assert.Single(_store.Devices).IsRemoved);

        AuthResult second = Pair(first.Device.Id);

        Assert.Equal(first.Device.Id, second.Device.Id);
        Assert.False(Assert.Single(_store.Devices).IsRemoved);
        Assert.Equal("token-invalid", _authenticator.Authenticate(Hello(first.Device.Id, first.Token), Address).Reason);
        Assert.Null(_authenticator.Authenticate(Hello(second.Device.Id, second.Token), Address).Reason);
    }

    [Fact]
    public void UnknownFieldsSurviveASave()
    {
        File.WriteAllText(StorePath, """
            {"hostId":"h1","theme":"new","devices":[{"id":"d1","name":"Old","kind":"android","colour":5}]}
            """);
        RemoteDeviceStore store = new(StorePath);
        store.SetEnabled(true);

        string json = File.ReadAllText(StorePath);
        Assert.Equal("h1", store.HostId);
        Assert.Contains("\"theme\"", json);
        Assert.Contains("\"colour\"", json);
        Assert.Equal(RemoteDeckProtocol.DefaultPort, store.Port);
    }

    [Fact]
    public void DevicesKeepTheirShape()
    {
        // As stage 3 wrote it.
        File.WriteAllText(StorePath, """
            {"hostId":"h1","enabled":true,"port":47815,"devices":[
              {"id":"d1","name":"Old","kind":"android","tokenHash":"x","lastSeen":"2026-12-15T21:00:00+00:00"},
              {"id":"d2","name":"Odd","kind":"android","columns":99,"rows":0,"dials":-1}]}
            """);
        RemoteDeviceStore store = new(StorePath);
        Assert.Equal([new RemoteDeckShape(4, 3, 2), new RemoteDeckShape(8, 1, 0)], store.Devices.Select(d => d.Shape));

        store.SetShape("d1", new RemoteDeckShape(5, 2, 6));
        store.SetShape("unknown", new RemoteDeckShape(5, 2, 6));
        store.Remove("d1");
        Assert.Equal(new RemoteDeckShape(5, 2, 6), store.ShapeOf("d1"));
        store = new RemoteDeviceStore(StorePath);
        Assert.Equal(new RemoteDeckShape(5, 2, 6), store.ShapeOf("d1"));
        Assert.Equal(new RemoteDeckShape(5, 2, 6), store.Pair("New", "android", "d1", out _).Shape);
        Assert.Equal(RemoteDeckShape.Default, store.Pair("Other", "android", null, out _).Shape);
        Assert.Equal(RemoteDeckShape.Default, store.ShapeOf("unknown"));

        Assert.Null(store.DisplayOf("d1"));
        store.SetDisplay("d1", new RemoteDisplay(1080, 2340));
        store.SetDisplay("unknown", new RemoteDisplay(1080, 2340));
        store = new RemoteDeviceStore(StorePath);
        Assert.Equal((new RemoteDisplay(1080, 2340), new RemoteDeckShape(5, 2, 6)), (store.DisplayOf("d1"), store.ShapeOf("d1")));
        Assert.Null(store.DisplayOf("unknown"));
    }

    [Fact]
    public void ShapeThatCannotBeStoredDoesNotApply()
    {
        AuthResult paired = Pair();
        BlockWrites();
        Assert.ThrowsAny<Exception>(() => _store.SetShape(paired.Device.Id, new RemoteDeckShape(1, 1, 0)));
        Assert.Equal(RemoteDeckShape.Default, _store.ShapeOf(paired.Device.Id));
    }

    [Theory]
    [InlineData("{ damaged")]
    [InlineData("null")]
    [InlineData("""{"devices":[null]}""")]
    public void DamagedFileIsKeptOrHealed(string content)
    {
        File.WriteAllText(StorePath, content);
        RemoteDeviceStore store = new(StorePath);
        store.SetEnabled(true);

        Assert.Empty(store.Devices);
        Assert.NotEmpty(store.HostId);
        if (!content.Contains("devices"))
            Assert.Equal(content, File.ReadAllText(StorePath + ".bad"));
    }

    [Fact]
    public void CodeWorksOnce()
    {
        PairingCode code = _codes.Issue(null);

        Assert.Equal("code-invalid", _authenticator.Authenticate(PairWith("wrong"), Address).Reason);
        Assert.Null(_authenticator.Authenticate(PairWith(code.Code), Address).Reason);
        Assert.Equal("code-invalid", _authenticator.Authenticate(PairWith(code.Code), Address).Reason);
    }

    [Fact]
    public void CodeExpiresAndIsReplaced()
    {
        PairingCode expired = _codes.Issue(null);
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(_codes.TryRedeem(expired.Code, out _));

        PairingCode replaced = _codes.Issue(null);
        PairingCode current = _codes.Issue("d1");
        Assert.False(_codes.TryRedeem(replaced.Code, out _));
        Assert.True(_codes.TryRedeem(current.Code, out string takeOver));
        Assert.Equal("d1", takeOver);

        PairingCode cancelled = _codes.Issue(null);
        _codes.Cancel();
        Assert.False(_codes.TryRedeem(cancelled.Code, out _));
    }

    [Fact]
    public void FailedAttemptsBlockTheAddress()
    {
        PairingCode code = _codes.Issue(null);
        for (int i = 0; i < 5; i++)
            Assert.Equal("code-invalid", _authenticator.Authenticate(PairWith("wrong"), Address).Reason);

        // The same address, written the way a dual-stack socket reports it.
        Assert.Equal("rate-limited", _authenticator.Authenticate(PairWith(code.Code), Address.MapToIPv6()).Reason);
        Assert.Null(_authenticator.Authenticate(PairWith(code.Code), IPAddress.Parse("192.168.1.9")).Reason);

        _time.Advance(TimeSpan.FromSeconds(61));
        Assert.Null(Pair().Reason);
    }

    [Fact]
    public void OtherMajorVersionDoesNotUseUpTheCode()
    {
        PairingCode code = _codes.Issue(null);

        Assert.Equal("protocol-version", _authenticator.Authenticate(PairWith(code.Code, 2), Address).Reason);
        Assert.Null(_authenticator.Authenticate(PairWith(code.Code), Address).Reason);
    }

    [Fact]
    public void OtherFirstMessagesAreRefused()
    {
        Assert.Equal("bad-message", _authenticator.Authenticate(new RemoteDeckMessage { Type = "key" }, Address).Reason);
        Assert.Equal("bad-message", _authenticator.Authenticate(new RemoteDeckMessage { Type = "pair" }, Address).Reason);
        Assert.Equal("bad-message", _authenticator.Authenticate(null, Address).Reason);
    }

    [Fact]
    public void LongOrEmptyNamesAreTamed()
    {
        RemoteDeckMessage message = PairWith(_codes.Issue(null).Code) with { Client = new ClientInfo(new string('x', 500) + "\n", null, null) };
        Assert.Equal(64, _authenticator.Authenticate(message, Address).Device.Name.Length);

        message = PairWith(_codes.Issue(null).Code) with { Client = null };
        Assert.Equal("Remote deck", _authenticator.Authenticate(message, Address).Device.Name);
    }

    /// <summary>A directory in the place of the temporary file makes every write fail.</summary>
    private void BlockWrites() => Directory.CreateDirectory(StorePath + ".tmp");

    [Fact]
    public void KnownDeviceConnectsWhenTheFileCannotBeWritten()
    {
        AuthResult paired = Pair();
        BlockWrites();

        Assert.Null(_authenticator.Authenticate(Hello(paired.Device.Id, paired.Token), Address).Reason);
    }

    [Fact]
    public void FailedPairingChangesNothing()
    {
        AuthResult paired = Pair();
        BlockWrites();

        Assert.ThrowsAny<Exception>(() => Pair());
        Assert.ThrowsAny<Exception>(() => Pair(paired.Device.Id));

        Assert.Equal(paired.Device.Id, Assert.Single(_store.Devices).Id);
        Assert.NotNull(_store.Authenticate(paired.Device.Id, paired.Token));
    }

    [Fact]
    public void RemovalTakesEffectWhenTheFileCannotBeWritten()
    {
        AuthResult paired = Pair();
        BlockWrites();

        Assert.ThrowsAny<Exception>(() => _store.Remove(paired.Device.Id));

        Assert.Null(_store.Authenticate(paired.Device.Id, paired.Token));
    }
}
