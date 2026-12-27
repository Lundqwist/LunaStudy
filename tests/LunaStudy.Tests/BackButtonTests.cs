using LunaStudy.UI;

namespace LunaStudy.Tests;

public class BackButtonTests
{
    [Fact]
    public void With_nothing_to_close_the_press_is_not_taken()
    {
        Assert.False(new BackButton().Press());
    }

    [Fact]
    public void The_newest_handler_that_takes_it_stops_the_older_ones()
    {
        var back = new BackButton();
        var asked = new List<string>();
        back.Add(() => { asked.Add("screen"); return true; });
        back.Add(() => { asked.Add("image"); return true; });

        Assert.True(back.Press());
        Assert.Equal(["image"], asked);
    }

    [Fact]
    public void A_handler_with_nothing_to_close_passes_the_press_on()
    {
        var back = new BackButton();
        var asked = new List<string>();
        back.Add(() => { asked.Add("screen"); return true; });
        back.Add(() => { asked.Add("first image"); return false; });
        back.Add(() => { asked.Add("second image"); return false; });

        Assert.True(back.Press());
        Assert.Equal(["second image", "first image", "screen"], asked);
    }

    [Fact]
    public void A_removed_handler_is_no_longer_asked()
    {
        var back = new BackButton();
        var asked = 0;
        bool Handler() { asked++; return true; }
        back.Add(Handler);
        back.Remove(Handler);

        Assert.False(back.Press());
        Assert.Equal(0, asked);
    }

    [Fact]
    public void Clearing_forgets_all_handlers()
    {
        var back = new BackButton();
        back.Add(() => true);
        back.Add(() => true);
        back.Clear();

        Assert.False(back.Press());
    }

    [Fact]
    public void A_handler_may_remove_itself_while_the_press_is_handled()
    {
        var back = new BackButton();
        var older = 0;
        back.Add(() => { older++; return true; });
        Func<bool> closing = null!;
        closing = () => { back.Remove(closing); return true; };
        back.Add(closing);

        Assert.True(back.Press());
        Assert.Equal(0, older);
        Assert.True(back.Press());
        Assert.Equal(1, older);
    }
}
