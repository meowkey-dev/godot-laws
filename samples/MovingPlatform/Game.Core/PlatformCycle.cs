namespace MovingPlatform.Core;

public enum Input { Idle, Jump }
public sealed record Frame(int CycleTick, int PlatformX, int RiderX, bool Riding);

public static class PlatformCycle
{
    public static Frame Step(Frame state, Input input)
    {
        int phase = (state.CycleTick + 1) % 8;
        int position = phase <= 4 ? phase : 8 - phase;
        bool riding = state.Riding && input != Input.Jump;
        return new(phase, position,
            state.RiderX + (riding ? position - state.PlatformX : 0), riding);
    }
}
