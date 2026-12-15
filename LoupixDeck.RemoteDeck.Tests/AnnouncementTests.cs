using System.Net.NetworkInformation;
using LoupixDeck.Services.RemoteDeck;
using Makaretu.Dns;

namespace LoupixDeck.RemoteDeck.Tests;

public sealed class AnnouncementTests
{
    [Theory]
    [InlineData("DESKTOP")]
    [InlineData("my.computer")]
    [InlineData("Büro PC")]
    [InlineData(@"back\slash")]
    public void ProfileFollowsTheProtocol(string hostName)
    {
        ServiceProfile profile = HostAnnouncement.CreateProfile("c0a8", hostName, 47815, ["192.168.1.5", "10.0.0.2"]);

        Assert.Equal([hostName], profile.InstanceName.Labels);
        Assert.Equal([hostName, "_loupixdeck", "_tcp", "local"], profile.FullyQualifiedName.Labels);
        SRVRecord service = profile.Resources.OfType<SRVRecord>().Single();
        Assert.Equal(47815, service.Port);
        Assert.Equal(["192.168.1.5", "10.0.0.2"], profile.Resources.OfType<ARecord>().Select(a => a.Address.ToString()));
        Assert.All(profile.Resources.OfType<ARecord>(), a => Assert.Equal(service.Target, a.Name));
        List<string> text = profile.Resources.OfType<TXTRecord>().Single().Strings;
        Assert.Contains("v=1", text);
        Assert.Contains("h=c0a8", text);
        Assert.Equal(profile.FullyQualifiedName,
            HostAnnouncement.CreateProfile("c0a8", hostName, 1, []).FullyQualifiedName);
    }

    [Fact]
    public void UnreadableAddressesAreNotAnError()
    {
        int reads = 0;
        using HostAnnouncement announcement = new(() =>
        {
            reads++;
            throw new NetworkInformationException();
        });

        announcement.Start("c0a8", "DESKTOP", 47815);
        announcement.Renew();

        Assert.Equal(2, reads);
    }

    [Fact]
    public void LongNameFitsIntoALabel()
    {
        ServiceProfile profile = HostAnnouncement.CreateProfile("c0a8", new string('ü', 40), 1, []);
        Assert.Equal([new string('ü', 31)], profile.InstanceName.Labels);
    }
}
