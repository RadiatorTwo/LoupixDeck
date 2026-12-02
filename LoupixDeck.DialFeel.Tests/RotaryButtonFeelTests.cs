using LoupixDeck.Models;
using LoupixDeck.Models.Converter;
using LoupixDeck.Models.Layers;
using LoupixDeck.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LoupixDeck.DialFeel.Tests;

public class RotaryButtonFeelTests
{
    private static readonly JsonSerializerSettings Settings = new()
    {
        Converters =
        {
            new ColorJsonConverter(),
            new SKBitmapBase64Converter(),
            new LayerJsonConverter()
        }
    };

    [Fact]
    public void DefaultDialOmitsTheFeelFields()
    {
        string json = JsonConvert.SerializeObject(new RotaryButton(0, "", ""), Settings);

        Assert.DoesNotContain("InvertTurn", json);
        Assert.DoesNotContain("DetentsPerStep", json);
        Assert.DoesNotContain("StepsPerDetent", json);
        Assert.DoesNotContain("Accelerate", json);
    }

    [Fact]
    public void AnOldProfileKeepsOneStepPerClick()
    {
        JObject old = JObject.Parse(JsonConvert.SerializeObject(new RotaryButton(0, "", ""), Settings));
        old.Remove("InvertTurn");
        old.Remove("DetentsPerStep");
        old.Remove("StepsPerDetent");
        old.Remove("Accelerate");

        RotaryButton loaded = JsonConvert.DeserializeObject<RotaryButton>(old.ToString(), Settings)!;

        Assert.NotNull(loaded);
        Assert.False(loaded.InvertTurn);
        Assert.Equal(1, loaded.DetentsPerStep);
        Assert.Equal(1, loaded.StepsPerDetent);
        Assert.False(loaded.Accelerate);

        string again = JsonConvert.SerializeObject(loaded, Settings);
        Assert.DoesNotContain("InvertTurn", again);
        Assert.DoesNotContain("DetentsPerStep", again);
        Assert.DoesNotContain("StepsPerDetent", again);
        Assert.DoesNotContain("Accelerate", again);
    }

    [Fact]
    public void AChangedFeelRoundTrips()
    {
        RotaryButton dial = new(0, "", "")
        {
            InvertTurn = true,
            DetentsPerStep = 2,
            StepsPerDetent = 3,
            Accelerate = true
        };

        RotaryButton loaded = JsonConvert.DeserializeObject<RotaryButton>(
            JsonConvert.SerializeObject(dial, Settings), Settings)!;

        Assert.True(loaded.InvertTurn);
        Assert.Equal(2, loaded.DetentsPerStep);
        Assert.Equal(3, loaded.StepsPerDetent);
        Assert.True(loaded.Accelerate);
    }

    [Fact]
    public void PastingAnOldDialClearsAChangedFeel()
    {
        RotaryButton source = new(0, "", "");
        RotaryButton target = new(4, "", "")
        {
            InvertTurn = true,
            DetentsPerStep = 3,
            StepsPerDetent = 2,
            Accelerate = true
        };

        ButtonSnapshot.Apply(ButtonSnapshot.Capture(source), target);

        Assert.Equal(4, target.Index);
        Assert.False(target.InvertTurn);
        Assert.Equal(1, target.DetentsPerStep);
        Assert.Equal(1, target.StepsPerDetent);
        Assert.False(target.Accelerate);
    }

    [Fact]
    public void ADialWithOnlyAChangedFeelIsNotEmpty()
    {
        RotaryButton dial = new(0, "", "");

        Assert.True(ButtonSnapshot.IsEmpty(dial));

        dial.InvertTurn = true;

        Assert.False(ButtonSnapshot.IsEmpty(dial));
    }

    [Fact]
    public void ClearRestoresTheDefaultFeel()
    {
        RotaryButton dial = new(0, "", "")
        {
            InvertTurn = true,
            DetentsPerStep = 2,
            StepsPerDetent = 3,
            Accelerate = true
        };

        ButtonContentReset.ClearRotaryContent(dial);

        Assert.False(dial.InvertTurn);
        Assert.Equal(1, dial.DetentsPerStep);
        Assert.Equal(1, dial.StepsPerDetent);
        Assert.False(dial.Accelerate);
    }
}
