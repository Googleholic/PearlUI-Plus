namespace PearUI.Actions;

/// <summary>What one of the user's own actions does.</summary>
public enum UserActionKind { Open, Web, Email, Command, Server, File, Text }

/// <summary>An action the user made, found in search by its name or its quick key. {query} in it stands for what is typed after that.</summary>
public sealed class UserAction
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>A short code ("em") that runs it.</summary>
    public string Key { get; set; } = "";
    public UserActionKind Kind { get; set; }
    /// <summary>The app, file, folder or address; the web search; who the email is to; the command; the id of a file action; or the text to paste.</summary>
    public string Target { get; set; } = "";
    /// <summary>The subject of an email, or the server a command runs on.</summary>
    public string Extra { get; set; } = "";
    /// <summary>Show a command in PearUI Terminal instead of running it out of sight. Server commands always are.</summary>
    public bool InTerminal { get; set; }
    /// <summary>Ask first. What looks as if it restarts or deletes something asks whatever this says.</summary>
    public bool Ask { get; set; }
    public bool Enabled { get; set; } = true;
}
