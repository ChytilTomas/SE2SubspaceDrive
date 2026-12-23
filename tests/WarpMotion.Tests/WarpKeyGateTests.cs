using SE2SubspaceDrive;
using Xunit;

public class WarpKeyGateTests
{
    [Theory]
    [InlineData(true, false, true, true, true)]     // new press in the control seat
    [InlineData(true, true, true, true, false)]     // held on
    [InlineData(true, false, false, true, false)]   // menu, terminal, inventory, text field, window in the background
    [InlineData(true, false, true, false, false)]   // walking, floating, spectator, passenger
    [InlineData(false, true, true, true, false)]    // released
    public void Only_a_new_press_in_the_control_seat_counts(bool held, bool wasHeld, bool accepts, bool piloting, bool expected) =>
        Assert.Equal(expected, WarpKeyGate.Pressed(held, wasHeld, accepts, piloting));

    [Fact]
    public void A_key_held_while_control_is_gained_needs_a_release_first()
    {
        // (held, piloting) per poll: pressed while walking, seat taken with the key down, released, pressed again
        (bool Held, bool Piloting)[] polls = [(true, false), (true, false), (true, true), (true, true), (false, true), (true, true), (true, true)];
        bool was = false;
        var pressed = new List<int>();
        for (int i = 0; i < polls.Length; i++)
        {
            if (WarpKeyGate.Pressed(polls[i].Held, was, true, polls[i].Piloting))
                pressed.Add(i);
            was = polls[i].Held;
        }
        Assert.Equal([5], pressed);
    }

    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(true, false, false, false)]     // no eligible generator on the ship or what is attached to it
    [InlineData(false, false, true, false)]     // not the pilot
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, false)]      // left the seat: the automatic rules apply, not the key
    public void Activation_needs_the_pilot_and_an_eligible_generator(bool seated, bool warping, bool eligible, bool expected) =>
        Assert.Equal(expected, WarpKeyGate.Toggle(seated, warping, () => eligible));

    [Fact]
    public void Manual_exit_never_depends_on_the_generators()
    {
        // not even asked: a generator that cannot be read must not be able to block the way out
        Assert.True(WarpKeyGate.Toggle(true, true, () => throw new InvalidOperationException("asked")));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]            // the level key keeps needing one, before and during a warp
    [InlineData(false, true, false)]
    public void Level_selection_needs_an_eligible_generator(bool seated, bool eligible, bool expected) =>
        Assert.Equal(expected, WarpKeyGate.Cycle(seated, () => eligible));
}
