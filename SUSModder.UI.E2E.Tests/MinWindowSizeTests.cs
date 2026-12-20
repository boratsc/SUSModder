using System.Drawing;
using FlaUI.Core.AutomationElements;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Shell-15: okno zmniejszone poniżej minimum zatrzymuje się na MinWidth/MinHeight (900x600), główne przyciski i przyciski
/// szuflady moda mieszczą się w oknie, a szuflada nie zasłania listy modów.
/// </summary>
[Trait("Area", "Shell")]
public class MinWindowSizeTests
{
    [Fact]
    public void ShrunkToMinimum_ActionsVisible_DrawerBesideList()
    {
        using var session = new AppSession("min-size");
        var main = session.CompleteFirstRun();
        var hwnd = main.Properties.NativeWindowHandle.Value;
        Native.ShowWindow(hwnd, Native.SW_RESTORE);
        Native.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 300, 200, Native.SWP_NOMOVE | Native.SWP_NOZORDER);
        Thread.Sleep(1500);

        var row = ModFlows.Row(session, main);
        row.AsListBoxItem().Select();
        var share = session.WaitForAny("ModSharePackButton");
        Thread.Sleep(1000); // animacja wysuwania szuflady
        var window = main.BoundingRectangle;
        session.Artifact("uia-min-size.txt", $"window {window}\n\n{session.DumpAll()}");
        Assert.True(window.Width >= 900 && window.Height >= 600, $"window shrank below the minimum: {window}");

        foreach (var (id, element) in new[] { "SettingsSidebarButton", "MoreMenuButton", "MyPacksTabButton" }
                     .Select(id => (id, session.WaitFor(main, id))).Append(("ModSharePackButton", share)))
        {
            var r = element.BoundingRectangle;
            Assert.True(!element.IsOffscreen && r.Width > 0 && Rectangle.Intersect(window, r) == r,
                $"{id} cut off at minimum size: {r} outside window {window} (see uia-min-size.txt)");
        }

        var drawer = main.FindFirstDescendant(cf => cf.ByClassName("ModDetailDrawer"));
        var list = row.Parent;
        Assert.True(drawer != null, "no ModDetailDrawer after selecting a mod (see uia-min-size.txt)");
        Assert.False(drawer!.BoundingRectangle.IntersectsWith(list.BoundingRectangle),
            $"drawer {drawer.BoundingRectangle} covers the mod list {list.BoundingRectangle} (see uia-min-size.txt)");
    }
}
