using SmartHome.Core.Devices;

namespace SmartHome.Core.Meters;

public enum CounterStep
{
    Forward,

    /// <summary> A little behind the last count: an older count, not a round. </summary>
    Stale,

    /// <summary> The counter went round its modulus. </summary>
    Wrapped,

    /// <summary> The device restarted and its counter started from zero. </summary>
    Restarted,
}

/// <summary>
/// The water is counted by the increase of the counter of the input, not by the number of its requests: a lost request
/// does not lose a pulse, a repeated one does not add one.
/// </summary>
public static class PulseCounting
{
    /// <summary>
    /// The state keeps the readings in order, so this is a guard: a count a little behind the last one adds nothing. A small count
    /// is a restart: the meter was at the start of its counter.
    /// </summary>
    public const int StaleWindow = 16;

    /// <param name="maxWrapSteps"> The most a round may add (<see cref="MeterService.MaxWrap"/>); more is taken for a restart. </param>
    /// <returns> The steps the counter made since <paramref name="last"/>. </returns>
    public static (int Steps, CounterStep Step) Next(int last, int count, PulseCounter counter, int maxWrapSteps)
    {
        if (count >= last)
            return (count - last, CounterStep.Forward);

        if (last - count <= StaleWindow && count > StaleWindow)
            return (0, CounterStep.Stale);

        // A round seen by the server is a few steps. A bigger one is a restart: taken for a round, it would add water that was
        // never used.
        var round = counter.Modulus - last + count;
        return round <= maxWrapSteps ? (round, CounterStep.Wrapped) : (count, CounterStep.Restarted);
    }
}
