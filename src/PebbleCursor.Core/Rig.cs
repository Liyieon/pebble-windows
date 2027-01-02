namespace PebbleCursor.Core;

public readonly record struct Pt(double X, double Y);
public sealed record Antenna(string Img, Pt Base, double Up, double Droop);
public sealed record Leg(string Shin, string Foot, Pt Hip, Pt Ankle, int Out);

/// <summary>The cut-out puppet: which picture sits where in the original 1024 px artwork, and where it turns.</summary>
public static class Rig
{
    /// <summary>Left, top, right, bottom of each picture.</summary>
    public static readonly IReadOnlyDictionary<string, double[]> Parts = new Dictionary<string, double[]>
    {
        ["a1"] = [52, 326, 248, 444], ["a2"] = [212, 148, 350, 308], ["a3"] = [386, 110, 464, 262], ["a4"] = [540, 84, 616, 258],
        ["shinl"] = [304, 812, 394, 912], ["footl"] = [196, 878, 356, 944], ["shinr"] = [654, 814, 752, 910], ["footr"] = [720, 870, 888, 940],
        ["body"] = [186, 212, 904, 872], ["lid"] = [310, 364, 818, 614], ["tuck"] = [202, 768, 858, 942], ["pupil"] = [460, 456, 652, 648],
    };
    public static readonly Antenna[] Antennae =
    [
        new("a1", new(236, 420), .5, -.75), new("a2", new(334, 290), .4, -.95),
        new("a3", new(446, 246), .2, -.9), new("a4", new(564, 242), -.05, .9),
    ];
    public static readonly Leg[] Legs =
    [
        new("shinl", "footl", new(366, 824), new(330, 900), -1), new("shinr", "footr", new(684, 828), new(738, 898), 1),
    ];
    public static readonly Pt Centre = new(545, 545), Eye = new(556, 552);
    public const double Ground = 935, Radius = 330;
    public static readonly Pt[] Hole =
    [
        new(318, 585), new(340, 480), new(400, 405), new(470, 368), new(545, 360), new(640, 385), new(710, 430), new(770, 490),
        new(835, 522), new(765, 590), new(655, 705), new(560, 737), new(500, 737), new(400, 695), new(345, 625),
    ];
}
