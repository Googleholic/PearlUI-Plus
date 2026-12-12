namespace PearUI.Core;

/// <summary>Something that takes a while (a conversion, a copy, a render), shown as a live activity in the menu bar. Safe to use from any thread.</summary>
public interface IActivity
{
    /// <param name="fraction">0 to 1, or null when it is not known how far along it is.</param>
    /// <param name="detail">A few words, such as "12 of 40" or "3 min left".</param>
    void Report(double? fraction, string detail = null);
    void Done(string message = null);
    void Fail(string message);
    /// <summary>Set when the user asks to stop it from the menu bar.</summary>
    CancellationToken Cancelled { get; }
}

public static class Activities
{
    /// <param name="open">What a click on it does (show the file, open the app); null: nothing.</param>
    public static IActivity Start(string title, string glyph = "\uE895", bool canCancel = false, Action open = null) => new Silent();

    private sealed class Silent : IActivity
    {
        public void Report(double? fraction, string detail = null) { }
        public void Done(string message = null) { }
        public void Fail(string message) { }
        public CancellationToken Cancelled => CancellationToken.None;
    }
}
