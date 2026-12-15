using LoupixDeck.Models.Portable;
using LoupixDeck.Services.Portable;
using LoupixDeck.Services.RemoteDeck;
using Newtonsoft.Json;

namespace LoupixDeck.RemoteDeck.Tests;

public sealed class PackageGridTests
{
    private static string Warning(int? columns, int? rows, int targetColumns, int targetRows, PackageKind kind = PackageKind.TouchPage) =>
        ProfilePackageService.GridWarning(new ProfilePackageManifest { Kind = kind, SourceColumns = columns, SourceRows = rows },
            new RemoteDeckShape(targetColumns, targetRows, 2).Geometry);

    [Theory]
    [InlineData(3, 4, 4, 3)]
    [InlineData(4, 3, 5, 3)]
    public void AnotherGridWarns(int columns, int rows, int targetColumns, int targetRows)
    {
        string warning = Warning(columns, rows, targetColumns, targetRows);
        Assert.Contains($"{columns} x {rows}", warning);
        Assert.Contains($"{targetColumns} x {targetRows}", warning);
    }

    [Fact]
    public void EqualOrUnknownGridDoesNotWarn()
    {
        Assert.Null(Warning(4, 3, 4, 3));
        Assert.Null(Warning(null, null, 4, 3));
    }

    [Fact]
    public void DialPageDoesNotWarn() => Assert.Null(Warning(3, 4, 4, 3, PackageKind.RotaryPage));

    [Fact]
    public void UnknownGridIsNotWritten()
    {
        Assert.DoesNotContain("SourceColumns", JsonConvert.SerializeObject(new ProfilePackageManifest()));
        ProfilePackageManifest read = JsonConvert.DeserializeObject<ProfilePackageManifest>(
            JsonConvert.SerializeObject(new ProfilePackageManifest { SourceColumns = 3, SourceRows = 4 }));
        Assert.Equal((3, 4), (read.SourceColumns, read.SourceRows));
    }
}
