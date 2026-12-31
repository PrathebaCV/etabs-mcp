namespace EtabsMcp;

public readonly record struct Xyz(double X, double Y, double Z)
{
    public static Xyz operator -(Xyz a, Xyz b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public double Dot(Xyz o) => X * o.X + Y * o.Y + Z * o.Z;
    public double Length => Math.Sqrt(Dot(this));
}

public record FrameLine(string Name, string Section, Xyz I, Xyz J);
public record WallPanel(string Name, IReadOnlyList<Xyz> Corners);

/// <summary>
/// A frame meeting a member's end. MeetsAt is I or J when that end of the frame is at the point, or
/// "along" when the frame passes through it. MomentReleased is true when the frame is pinned (M3) there.
/// </summary>
public record ConnectedFrame(
    string UniqueName, string Label, string Story, string Type, string Section, string MeetsAt, bool MomentReleased);

/// <summary>Works out what meets each end of a member and how it is supported. No ETABS dependency.</summary>
public static class MemberGeometry
{
    /// <summary>
    /// Where a frame touches a point. ETABS lists only frames that end at a joint, so a beam resting on the
    /// middle of an undivided girder would look unsupported if geometry were not checked.
    /// </summary>
    public static string? MeetsAt(FrameLine frame, Xyz point, double tolerance)
    {
        if ((point - frame.I).Length <= tolerance) return "I";
        if ((point - frame.J).Length <= tolerance) return "J";
        return DistanceToSegment(point, frame.I, frame.J) <= tolerance ? "along" : null;
    }

    /// <summary>True when the point lies on a vertical wall panel, including on its edges.</summary>
    public static bool Touches(WallPanel wall, Xyz point, double tolerance)
    {
        if (wall.Corners.Count < 3) return false;
        if (point.Z < wall.Corners.Min(c => c.Z) - tolerance || point.Z > wall.Corners.Max(c => c.Z) + tolerance) return false;
        // In plan a vertical wall is a line, so its two ends are the pair of corners furthest apart.
        var plan = wall.Corners.Select(c => c with { Z = 0 }).ToList();
        var (a, b) = plan.SelectMany(p => plan, (p, q) => (p, q)).MaxBy(e => (e.p - e.q).Length);
        return DistanceToSegment(point with { Z = 0 }, a, b) <= tolerance;
    }

    /// <summary>What holds this end up: restraint, column, wall, beam, pinned members only, or none.</summary>
    public static string Support(bool restrained, bool wall, IReadOnlyList<ConnectedFrame> frames) =>
        restrained ? "restraint"
        : frames.Any(f => f.Type is "Column" or "Brace") ? "column"
        : wall ? "wall"
        : frames.Any(f => f.MeetsAt == "along" || !f.MomentReleased) ? "beam"
        : frames.Count > 0 ? "pinned members only"
        : "none";

    /// <summary>
    /// True when one end is held with moment continuity, the other end has nothing holding it up, and there is no
    /// support in between. A beam running on over a column is an overhang, which behaves differently.
    /// </summary>
    public static bool LikelyCantilever(string type, string supportI, bool releasedI, string supportJ, bool releasedJ, bool heldBetween)
    {
        return type == "Beam" && !heldBetween && ((Holds(supportI) && !releasedI && !Holds(supportJ)) || (Holds(supportJ) && !releasedJ && !Holds(supportI)));
        static bool Holds(string support) => support is not ("pinned members only" or "none");
    }

    /// <summary>Distance from end I to a point on the member between its ends. Null when the point is elsewhere.</summary>
    public static double? Station(FrameLine member, Xyz point, double tolerance) =>
        MeetsAt(member, point, tolerance) == "along" ? (point - member.I).Length : null;

    private static double DistanceToSegment(Xyz p, Xyz a, Xyz b)
    {
        var ab = b - a;
        var square = ab.Dot(ab);
        var t = square == 0 ? 0 : Math.Clamp((p - a).Dot(ab) / square, 0, 1);
        return (p - new Xyz(a.X + t * ab.X, a.Y + t * ab.Y, a.Z + t * ab.Z)).Length;
    }
}
