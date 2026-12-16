using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.Services;
using LoupixDeck.Services.Folders;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>Renaming and deleting a folder reaches the keys that have no place in the grid right now.</summary>
public sealed class ParkedFolderLinkTests
{
    private readonly LoupedeckConfig _config = new();
    private readonly Workspace _workspace = new();
    private readonly TouchButtonPage _page = new(12);
    private readonly CustomFolder _folder = new() { Name = "Old" };
    private readonly CustomFolderService _service;

    public ParkedFolderLinkTests()
    {
        _workspace.TouchButtonPages.Add(_page);
        _workspace.Folders.Add(_folder);
        Profile profile = new();
        profile.Workspaces.Add(_workspace);
        _config.Profiles.Add(profile);
        _config.ActiveProfileId = profile.Id;
        _config.ActiveWorkspaceId = _workspace.Id;
        _service = new CustomFolderService(_config, null, null);
    }

    /// <summary>Puts a key for the folder in the last cell and shrinks the grid, so the key is parked.</summary>
    private TouchButton ParkLink(string command, string label = "Old")
    {
        TouchButton key = _page.TouchButtons[11];
        key.Command = command;
        key.States[0].Layers.Add(new TextLayer { Text = label });
        ShapeFitter.Fit(_config, new RemoteDeckShape(3, 2, 2));
        Assert.Same(key, Assert.Single(_page.ParkedKeys).Button);
        return key;
    }

    private void GrowAgain() => ShapeFitter.Fit(_config, RemoteDeckShape.Default);

    private static string LabelOf(TouchButton key) => Assert.Single(key.States[0].Layers.OfType<TextLayer>()).Text;

    [Theory]
    [InlineData("Old", "New")]
    [InlineData("Mine", "Mine")]
    public void RenameReachesTheLabelOfAParkedKey(string label, string expected)
    {
        ParkLink(FolderCommand.Build(_folder.Id), label);
        _service.Rename(_folder, "New");
        GrowAgain();
        Assert.Equal(expected, LabelOf(_page.TouchButtons[11]));
    }

    [Fact]
    public void DeleteCountsParkedLinks()
    {
        ParkLink(FolderCommand.Build(_folder.Id));
        Assert.Equal(1, _service.GetDeleteImpact(_folder).Links);
    }

    [Fact]
    public async Task DeleteRemovesAParkedKeyThatOnlyOpenedTheFolder()
    {
        ParkLink(FolderCommand.Build(_folder.Id));
        await _service.Delete(_folder);
        Assert.Empty(_page.ParkedKeys);
        Assert.True(ButtonSnapshot.IsEmpty(_page));
        GrowAgain();
        Assert.True(ButtonSnapshot.IsEmpty(_page.TouchButtons[11]));
    }

    [Fact]
    public async Task DeleteKeepsTheRestOfAParkedKey()
    {
        CustomFolder other = new() { Name = "Other" };
        _workspace.Folders.Add(other);
        TouchButton key = ParkLink(FolderCommand.Build(_folder.Id));
        key.States.Add(new ButtonState { Command = FolderCommand.Build(other.Id) });

        await _service.Delete(_folder);
        GrowAgain();

        Assert.Same(key, _page.TouchButtons[11]);
        Assert.Equal([other.Id], key.States.SelectMany(state => FolderCommand.ReferencedFolders(state.Command)));
    }

    [Fact]
    public void DanglingLinkOfAParkedKeyIsRemoved()
    {
        ParkLink(FolderCommand.Build(Guid.NewGuid()));
        Assert.Equal(1, FolderReferenceCleaner.CleanDangling(_workspace));
        Assert.Empty(_page.ParkedKeys);
    }
}
