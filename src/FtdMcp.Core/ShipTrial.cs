namespace FtdMcp.Core;

// A brief series of readings is a troubleshooting aid, not a stability calculation.
public sealed class ShipTrial
{
    private readonly Queue<(double Roll,double Pitch)> samples = new();
    private double last = double.NegativeInfinity;
    private int blocks;
    public int Count => samples.Count;

    private static double Signed(double angle) => angle - 360 * Math.Floor((angle+180) / 360);

    public void Observe(double seconds, int blockCount, double roll, double pitch)
    {
        if (blockCount != blocks || seconds < last || seconds-last > 3)
        {
            samples.Clear();
            blocks = blockCount;
        }
        if (samples.Count > 0 && seconds-last < .95) return;
        if (double.IsNaN(roll) || double.IsNaN(pitch) || double.IsInfinity(roll) || double.IsInfinity(pitch)) return;
        last = seconds;
        samples.Enqueue((Signed(roll), Signed(pitch)));
        if (samples.Count > 12) samples.Dequeue();
    }

    public string Advice(ShipReading ship)
    {
        var notes = new List<string>();
        if (ship.Engines > 0 && ship.Materials <= 0)
            notes.Add("Fuel engines have no reported materials. Check supply before testing thrust.");
        else if (ship.Engines > 0 && ship.MaxPower <= 0)
            notes.Add("No available engine power reported. Check engine connections and materials.");
        if (ship.Propulsion == 0) notes.Add("No propulsion modules reported. Verify the propulsion layout.");
        if (Count < 6) notes.Add("Keep the ship at rest and inspect again after six seconds for roll and trim checks.");
        else
        {
            var recent = samples.ToArray();
            bool Bias(Func<(double Roll,double Pitch),double> axis) =>
                recent.Count(s => axis(s) >= 5) >= Count * .8 || recent.Count(s => axis(s) <= -5) >= Count * .8;
            if (Bias(s => s.Roll))
                notes.Add("Repeated list to one side. Check flooding and balance port and starboard loads.");
            else if (recent.Any(s => s.Roll >= 8) && recent.Any(s => s.Roll <= -8))
                notes.Add("Roll crossed eight degrees in both directions. Try lowering existing weight symmetrically.");
            if (Bias(s => s.Pitch))
                notes.Add("Repeated bow or stern trim. Check flooding and move weight toward the higher end.");
            if (notes.Count == 0) notes.Add("No sustained five-degree bias or large roll reversal detected in this short sample.");
            notes.Add("Verify in comparable waves at rest. Test one change on a copy within the original brief.");
        }
        return string.Join(" ",notes);
    }
}
