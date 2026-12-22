using PearUI.Shell;
using K = PearUI.Shell.Keys;

namespace PearUI.MenuBar;

/// <summary>
/// The ready-made menus of DaVinci Resolve, Outlook (classic) and the Claude app, with the shortcuts these apps come with. None of them gives its real menu
/// away: Resolve names only the titles, Outlook has a ribbon, and the Claude app hides its menu.
/// </summary>
public partial class MenuBarWindow
{
    private static readonly string[] ResolveTitles = { "File", "Edit", "Timeline", "Mark", "Playback", "View", "Workspace", "Window", "Help" };
    private static readonly string[] OutlookTitles = { "File", "Edit", "View", "Message", "Go", "Window", "Help" };
    private static readonly string[] ClaudeTitles = { "File", "Edit", "View", "Window", "Help" };

    private List<GlassMenu.Entry> MoreMenus(string title)
    {
        const byte C = K.Ctrl, S = K.Shift, A = K.Alt, Plus = 0xBB, Minus = 0xBD, Space = 0x20, F9 = 0x78, F11 = 0x7A, Comma = 0xBC, Slash = 0xBF, Back = 0xDC;
        GlassMenu.Entry Key(string label, string gesture, params byte[] keys) => Item(label, () => K.SendTo(_menuTarget, keys), gesture);
        GlassMenu.Entry Letter(string label, char letter, params byte[] with) =>
            Key(label, string.Concat(with.Select(w => w switch { C => "Ctrl+", S => "Shift+", _ => "Alt+" })) + letter, with.Append((byte)letter).ToArray());

        switch (_profile)
        {
            case Profile.Resolve:
                return title switch
                {
                    "File" => Menu(
                        Letter("New Timeline…", 'N', C),
                        Letter("Import Media…", 'I', C),
                        null,
                        Letter("Save Project", 'S', C),
                        Letter("Export Project…", 'E', C),
                        null,
                        Letter("Project Manager", '1', S),
                        Letter("Project Settings…", '9', S)),
                    "Edit" => Menu(
                        Letter("Undo", 'Z', C),
                        Letter("Redo", 'Z', C, S),
                        null,
                        Letter("Cut", 'X', C),
                        Letter("Copy", 'C', C),
                        Letter("Paste", 'V', C),
                        Letter("Paste Insert", 'V', C, S),
                        Letter("Paste Attributes…", 'V', A),
                        null,
                        Letter("Select All", 'A', C),
                        Letter("Deselect All", 'A', C, S)),
                    "Timeline" => Menu(
                        Key("Split Clips", "Ctrl+\\", C, Back),
                        Key("Join Clips", "Alt+\\", A, Back),
                        null,
                        Letter("Snapping", 'N'),
                        Letter("Linked Selection", 'L', C, S),
                        Letter("Link Clips", 'L', C, A)),
                    "Mark" => Menu(
                        Letter("Mark In", 'I'),
                        Letter("Mark Out", 'O'),
                        Letter("Mark Clip", 'X'),
                        Letter("Clear In and Out", 'X', A),
                        null,
                        Letter("Add Marker", 'M')),
                    "Playback" => Menu(
                        Key("Play or Stop", "Space", Space),
                        Letter("Play Backwards", 'J'),
                        Letter("Play Forwards", 'L'),
                        Key("Loop", "Ctrl+/", C, Slash)),
                    "View" => Menu(
                        Letter("Cinema Viewer", 'F', C),
                        null,
                        Key("Zoom In", "Ctrl++", C, Plus),
                        Key("Zoom Out", "Ctrl+-", C, Minus),
                        Letter("Zoom to Fit", 'Z', S)),
                    "Workspace" => Menu(   // the pages keep their English names in every language, as in the app
                        Letter("Media", '2', S),
                        Letter("Cut Page", '3', S),
                        Letter("Edit Page", '4', S),
                        Letter("Fusion", '5', S),
                        Letter("Color Page", '6', S),
                        Letter("Fairlight", '7', S),
                        Letter("Deliver", '8', S)),
                    _ => null,
                };

            case Profile.Outlook:
                return title switch
                {
                    "File" => Menu(
                        Letter("New Message", 'M', C, S),
                        Letter("New Appointment", 'A', C, S),
                        Letter("New Meeting", 'Q', C, S),
                        Letter("New Contact", 'C', C, S),
                        Letter("New Task", 'K', C, S),
                        null,
                        Letter("Print…", 'P', C)),
                    "Edit" => Menu(
                        Letter("Undo", 'Z', C),
                        null,
                        Letter("Cut", 'X', C),
                        Letter("Copy", 'C', C),
                        Letter("Paste", 'V', C),
                        Letter("Select All", 'A', C),
                        null,
                        Letter("Find…", 'E', C)),
                    "View" => Menu(
                        Letter("Mail", '1', C),
                        Letter("Calendar", '2', C),
                        Letter("Contacts", '3', C),
                        Letter("Tasks", '4', C)),
                    "Message" => Menu(
                        Letter("Reply", 'R', C),
                        Letter("Reply All", 'R', C, S),
                        Letter("Forward Message", 'F', C),
                        null,
                        Letter("Mark as Read", 'Q', C),
                        Letter("Mark as Unread", 'U', C),
                        Letter("Move to Folder…", 'V', C, S),
                        Letter("Delete", 'D', C)),
                    "Go" => Menu(
                        Letter("Inbox", 'I', C, S),
                        Letter("Address Book", 'B', C, S),
                        null,
                        Key("Send and Receive", "F9", F9)),
                    _ => null,
                };

            case Profile.Claude:
                return title switch
                {
                    "File" => Menu(
                        Letter("New Session", 'N', C),
                        Letter("New Window", 'N', C, A, S),
                        Letter("Open Folder…", 'O', C, S),
                        null,
                        Letter("Reopen Closed Session", 'T', C, S),
                        Letter("Close", 'W', C),
                        null,
                        Key("Settings…", "Ctrl+,", C, Comma)),
                    "View" => Menu(
                        Letter("Command Palette…", 'K', C),
                        Letter("Show or Hide Side Bar", 'B', C),
                        null,
                        Letter("Actual Size", '0', C),
                        Key("Zoom In", "Ctrl++", C, Plus),
                        Key("Zoom Out", "Ctrl+-", C, Minus),
                        null,
                        Key("Enter Full Screen", "F11", F11)),
                    _ => null,   // Edit and the others: the general ones do
                };

            default:
                return null;
        }
    }
}
