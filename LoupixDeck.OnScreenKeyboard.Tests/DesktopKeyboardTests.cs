using LoupixDeck.Services.SystemKeyboard;

namespace LoupixDeck.OnScreenKeyboardTests;

public class DesktopKeyboardTests
{
    [Fact]
    public void Linux_AStandaloneKeyboardWinsOverKde()
    {
        DesktopKeyboardRequest request = DesktopKeyboardPlanner.Toggle(Linux(program: "onboard", running: false, kde: true, active: false));

        Assert.Equal(DesktopKeyboardKind.Program, request.Kind);
        Assert.Equal("onboard", request.Program);
        Assert.True(request.Show);
    }

    [Fact]
    public void Linux_ARunningStandaloneKeyboardIsHidden()
    {
        DesktopKeyboardRequest request = DesktopKeyboardPlanner.Toggle(Linux(program: "wvkbd-mobintl", running: true, kde: true, active: true));

        Assert.Equal(DesktopKeyboardKind.Program, request.Kind);
        Assert.False(request.Show);
    }

    [Fact]
    public void Linux_KdeShowsWhenNothingElseIsInstalled()
    {
        DesktopKeyboardRequest request = DesktopKeyboardPlanner.Toggle(Linux(program: null, running: false, kde: true, active: false));

        Assert.Equal(DesktopKeyboardKind.Kde, request.Kind);
        Assert.True(request.Show);
    }

    [Fact]
    public void Linux_KdeHidesWhenItIsAlreadyOn()
    {
        DesktopKeyboardRequest request = DesktopKeyboardPlanner.Toggle(Linux(program: null, running: false, kde: true, active: true));

        Assert.Equal(DesktopKeyboardKind.Kde, request.Kind);
        Assert.False(request.Show);
    }

    [Fact]
    public void Linux_NothingFoundDoesNothing()
    {
        DesktopKeyboardRequest request = DesktopKeyboardPlanner.Toggle(Linux(program: null, running: false, kde: false, active: false));

        Assert.Equal(DesktopKeyboardKind.None, request.Kind);
    }

    [Fact]
    public void Windows_StartsOskWhenItIsNotRunning()
    {
        DesktopKeyboardRequest request = DesktopKeyboardPlanner.Toggle(new(true, false, "onboard", true, false, false, true, true));

        Assert.Equal(DesktopKeyboardKind.WindowsOsk, request.Kind);
        Assert.True(request.Show);
    }

    [Fact]
    public void Windows_HidesOskWhenItIsRunning()
    {
        DesktopKeyboardRequest request = DesktopKeyboardPlanner.Toggle(new(true, false, null, false, true, false, false, false));

        Assert.Equal(DesktopKeyboardKind.WindowsOsk, request.Kind);
        Assert.False(request.Show);
    }

    [Fact]
    public void Mac_TogglesKeyboardViewer()
    {
        DesktopKeyboardRequest show = DesktopKeyboardPlanner.Toggle(new(false, true, null, false, false, false, false, false));
        DesktopKeyboardRequest hide = DesktopKeyboardPlanner.Toggle(new(false, true, null, false, false, true, false, false));

        Assert.Equal(DesktopKeyboardKind.MacViewer, show.Kind);
        Assert.True(show.Show);
        Assert.False(hide.Show);
    }

    [Fact]
    public void Live_KdeActiveFlipsAndRestores()
    {
        if (Environment.GetEnvironmentVariable("LOUPIX_OSK_LIVE") != "1")
            return;

        DesktopKeyboardState before = DesktopKeyboard.Capture();
        if (!before.KdePresent || before.LinuxProgram != null)
            return;

        try
        {
            Assert.True(DesktopKeyboard.Toggle());
            Assert.Equal(!before.KdeActive, DesktopKeyboard.Capture().KdeActive);
        }
        finally
        {
            if (DesktopKeyboard.Capture().KdeActive != before.KdeActive)
                DesktopKeyboard.Toggle();
        }

        Assert.Equal(before.KdeActive, DesktopKeyboard.Capture().KdeActive);
    }

    private static DesktopKeyboardState Linux(string program, bool running, bool kde, bool active)
        => new(false, false, program, running, false, false, kde, active);
}
