using PearUI.ControlCenter;
using PearUI.Workspaces;

namespace PearUI.ControlCenter
{
    public partial class FocusMode
    {
        /// <summary>It has Dock icons of its own (<see cref="Pins"/>) instead of the usual ones.</summary>
        public bool OwnPins { get; set; }
        public List<PearUI.Core.PinnedApp> Pins { get; set; } = new();
    }
}

namespace PearUI.Core
{
    public partial class AppSettings : IWorkspaceSettings
    {
        /// <summary>Off: the modes are plain focus modes, as before workspaces existed.</summary>
        public bool WorkspacesEnabled { get; set; } = true;
        /// <summary>The wallpaper each desktop had before a workspace gave it another, until it is put back. Saved, so a crash can't lose it.</summary>
        public Dictionary<string, string> WallpapersBeforeWorkspaces { get; set; } = new();
        /// <summary>The desktops there were when the first of those was replaced: whatever picture they have is their own.</summary>
        public List<Guid> DesktopsBeforeWorkspaces { get; set; } = new();
    }
}
