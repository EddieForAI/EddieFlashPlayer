namespace MpvNet;

public record SeekPreferences(int Small = 5, int Medium = 30, int Large = 60,
    bool Enabled = false, bool Percent = false, int Seconds = 90, double Percentage = 20)
{
    public int Span(int step) => step switch { 1 => Small, 2 => Medium, 3 => Large, _ => 0 };
    public bool IsValid() => Small > 0 && Medium > 0 && Large > 0 && Seconds >= 0 &&
        Percentage >= 0 && Percentage < 100;
    public static double Nearest(double target, double before, double after) =>
        after - target < target - before - 0.000001 ? after : before;
}
