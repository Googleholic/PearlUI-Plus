namespace PearUI.Actions;

/// <summary>The part of a video that is kept, in frames counted from 0. Both ends belong to it, and it never gets shorter than one frame.</summary>
internal sealed class ReelTrim(int frames, double fps, double offset)
{
    public int Frames { get; } = Math.Max(1, frames);
    public int First { get; private set; }
    public int Last { get; private set; } = Math.Max(1, frames) - 1;

    /// <summary>Nothing is cut off.</summary>
    public bool Whole => First == 0 && Last == Frames - 1;
    /// <summary>In seconds from the start of the file (its sound can start before the picture).</summary>
    public double From => offset + First / fps;
    public double Length => (Last - First + 1) / fps;

    /// <summary>Moves one end and returns where it came to be.</summary>
    public int Move(bool first, int frame) => first ? First = Math.Clamp(frame, 0, Last) : Last = Math.Clamp(frame, First, Frames - 1);

    /// <summary>The end that a click there means: the nearer one, and between two that stand together the one it can move.</summary>
    public bool NearerFirst(int frame) => frame <= First || (frame < Last && frame - First < Last - frame);

    // The left side of a frame is where it starts, so the right end stands after its frame.
    public double FirstPlace => (double)First / Frames;
    public double LastPlace => (Last + 1.0) / Frames;
    public int FrameAt(double place, bool first) => (int)Math.Clamp(Math.Round(place * Frames) - (first ? 0 : 1), 0, Frames - 1);
}
