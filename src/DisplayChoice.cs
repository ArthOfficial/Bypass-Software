using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace BypassSoftware
{
    internal sealed class DisplayChoice
    {
        public readonly string Title;
        public readonly Rectangle Area;
        public readonly string DeviceName;

        public DisplayChoice(string title, Rectangle area, string deviceName)
        {
            Title = title;
            Area = area;
            DeviceName = deviceName;
        }

        public static DisplayChoice[] Available()
        {
            var screens = Screen.AllScreens.OrderByDescending(screen => screen.Primary)
                .ThenBy(screen => screen.Bounds.Left).ThenBy(screen => screen.Bounds.Top).ToArray();
            if (screens.Length == 1)
                return new[] { new DisplayChoice("Entire screen", screens[0].Bounds, screens[0].DeviceName) };
            if (screens.Length == 0) return new DisplayChoice[0];
            var all = new[] { new DisplayChoice("All displays", SystemInformation.VirtualScreen, null) };
            return all.Concat(screens.Select((screen, index) => new DisplayChoice(
                "Display " + (index + 1) + (screen.Primary ? " (primary)" : ""), screen.Bounds, screen.DeviceName))).ToArray();
        }

        public override string ToString() { return Title + "  ·  " + Area.Width + " × " + Area.Height; }
    }
}
