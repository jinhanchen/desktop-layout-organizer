using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class Organizer
{
    private bool DesktopLayerEnabled { get { return file != null && data.UseDesktopLayer; } }
    private DesktopLayerWindow desktopLayer;
    private bool DesktopLayerReady
    {
        get { return desktopLayer != null && !desktopLayer.IsDisposed &&
            desktopLayer.IsHandleCreated && desktopLayer.Visible; }
    }
    private IntPtr desktopLayerHost;
    private Action<DesktopView.DesktopItem[]> desktopLayerRead;
    private bool desktopLayerLoadingImages;
    private readonly GroupIconLoader desktopIcons = new GroupIconLoader(ShellIcons.ReadDesktopBitmap,
        Environment.ProcessorCount >= 8 ? 2 : 1);
    private long? desktopReadFailureSince;
    private int renameRevision;

    internal void SelectGroupItem(GroupWindow target, string path)
    {
        if (desktopLayer != null && !desktopLayer.IsDisposed) desktopLayer.ClearSelection();
        ClearGroupSelection(target);
        if (target != null) target.SetSelection(path);
        if (DesktopLayerReady) desktopLayer.FocusForGroup();
    }

    private bool GroupKey(Keys keys)
    {
        var selected = windows.FirstOrDefault(window => window.Visible && window.SelectedPath != null);
        return selected != null && selected.HandleItemKey(keys);
    }

    internal void ClearGroupSelection(GroupWindow except = null)
    {
        foreach (var window in windows)
            if (window != except && window.SelectedPath != null) window.SetSelection(null);
    }

    private void AddDesktopLayerMenu()
    {
        var entry = new ToolStripMenuItem("桌面窗口（预览）");
        entry.Click += delegate {
            if (!DesktopLayerEnabled && !desktopFilter.Restore())
            {
                MessageBox.Show("资源管理器暂时无法恢复原图标，请稍后再试。", "无法打开桌面窗口");
                return;
            }
            bool previous = DesktopLayerEnabled;
            data.UseDesktopLayer = !previous;
            if (!Write(delegate { data.UseDesktopLayer = previous; })) return;
            if (!DesktopLayerEnabled) CloseDesktopLayer();
            nextIconCheck = 0;
            RefreshVisibility();
        };
        trayMenu.Opening += delegate { entry.Checked = DesktopLayerEnabled; };
        trayMenu.Items.Add(entry);
    }

    private void UpdateDesktopLayer(long now)
    {
        nextIconCheck = now + (DesktopLayerReady ? 900 : 150);
        var host = Platform.DesktopViewWindow(Platform.DesktopHost());
        if (host == IntPtr.Zero || iconWindow == IntPtr.Zero || active == null || wallpaperOnly)
        {
            CloseDesktopLayer();
            return;
        }
        // Display and wake hints can settle back to the exact same topology.
        // Defer new geometry without tearing down a working desktop.
        if (DisplaySwitching) { nextIconCheck = now + 150; return; }
        if (desktopLayerRead != null || (desktopLayer != null && desktopLayer.InputBusy)) return;
        if (Control.MouseButtons != MouseButtons.None) { nextIconCheck = now + 180; return; }
        var source = iconWindow;
        int revision = renameRevision;
        desktopLayerRead = delegate(DesktopView.DesktopItem[] items) {
            desktopLayerRead = null;
            if (revision != renameRevision) { nextIconCheck = 0; return; }
            if (disposed || !DesktopLayerEnabled || DisplaySwitching || wallpaperOnly) return;
            if (Control.MouseButtons != MouseButtons.None || dragging || (desktopLayer != null && desktopLayer.InputBusy))
            {
                nextIconCheck = 0;
                return;
            }
            var currentHost = Platform.DesktopHost();
            if (source != iconWindow || host != Platform.DesktopViewWindow(currentHost) ||
                source != Platform.DesktopIconWindow(currentHost))
            {
                CloseDesktopLayer();
                return;
            }
            if (items == null)
            {
                // A single Explorer refresh can trigger many reads in one frame.
                // Use the same grace period as the desktop icon mask.
                long failedAt = clock.ElapsedMilliseconds;
                if (!desktopReadFailureSince.HasValue) desktopReadFailureSince = failedAt;
                if (failedAt - desktopReadFailureSince.Value >= 2700) CloseDesktopLayer();
                nextIconCheck = failedAt + 180;
                return;
            }
            desktopReadFailureSince = null;

            try
            {
                int iconSize = DesktopLayerWindow.ImagePixels(items.Length == 0 ? 0 : items[0].LogicalIconSize,
                    Platform.WindowDpi(source, 96));
                if (desktopLayerHost != host || desktopLayer == null || desktopLayer.IsDisposed ||
                    !desktopLayer.IsHandleCreated)
                {
                    CloseDesktopLayer();
                    desktopLayer = new DesktopLayerWindow(host, iconSize);
                    desktopLayer.RenameItem = RenameItem;
                    desktopLayer.GroupKey = GroupKey;
                    desktopLayer.DesktopBlur += delegate {
                        foreach (var window in windows) window.CancelPendingRename();
                    };
                    desktopLayer.DesktopInput += delegate { ClearGroupSelection(); };
                    desktopLayer.RefreshRequested += delegate {
                        foreach (var window in windows) window.RetryFailedIcons();
                        if (DesktopLayerReady) LoadDesktopLayerImages(desktopLayer);
                        SyncDesktopIcons(true);
                    };
                    desktopLayerHost = host;
                }
                var bounds = active.Displays.Select(display => display.Bounds).Aggregate(Rectangle.Union);
                Point[] hiddenSlots;
                var loose = DesktopLayerWindow.LooseItems(items, data.Groups.SelectMany(group => group.Paths),
                    out hiddenSlots);
                if (desktopLayer.AwaitStableLayout(loose, clock.ElapsedMilliseconds))
                {
                    nextIconCheck = clock.ElapsedMilliseconds + 100;
                    return;
                }
                // Reserve the entire current page, including groups waiting for this first frame.
                var groups = windows.Select(window => window.Bounds).ToArray();
                var work = active.Displays.Select(display => display.Work).ToArray();
                var layer = desktopLayer;
                bool firstFrame = !DesktopLayerReady;
                bool shown = layer.UpdateDesktop(bounds, material, source, loose, groups, work, iconSize, hiddenSlots);
                if (disposed || desktopLayer != layer) return;
                if (!shown || !DesktopLayerReady)
                {
                    CloseDesktopLayer();
                    return;
                }
                LoadDesktopLayerImages(layer);
                if (firstFrame)
                {
                    nextIconCheck = clock.ElapsedMilliseconds + 900;
                    RefreshVisibility();
                }
            }
            catch (Win32Exception error)
            {
                Trace.WriteLine(error);
                CloseDesktopLayer();
            }
        };
        desktopInventory.Request(desktopLayerRead);
    }

    private void CloseDesktopLayer()
    {
        desktopReadFailureSince = null;
        if (desktopLayerRead != null)
        {
            desktopInventory.Forget(desktopLayerRead);
            desktopLayerRead = null;
        }
        var window = desktopLayer;
        desktopLayer = null;
        desktopLayerHost = IntPtr.Zero;
        if (!disposed && DesktopLayerEnabled && !wallpaperOnly)
            foreach (var group in windows)
                if (group.Visible) group.Hide();
        if (window != null) window.Dispose();
    }

    private void LoadDesktopLayerImages(DesktopLayerWindow window)
    {
        if (desktopLayerLoadingImages) return;
        var paths = window.MissingImages();
        if (paths.Length == 0) return;

        desktopLayerLoadingImages = true;
        int pixels = window.IconSize;
        int revision = window.ArtworkRevision;
        // Keep desktop reads independent of slow group shortcuts. Reuse the STA
        // workers across batches and publish each finished image on the UI thread.
        int remaining = paths.Length;
        desktopIcons.RequestDesktopBatch(paths, pixels, delegate(string path, Bitmap image) {
            // A refresh can arrive before the very first image has a cache entry.
            // The superseded batch must not overwrite the refresh or restart its failure delay.
            if (!disposed && desktopLayer == window && !window.IsDisposed && window.IconSize == pixels &&
                revision == window.ArtworkRevision)
                window.SetImage(path, image);
            if (--remaining != 0) return;
            desktopLayerLoadingImages = false;
            if (!disposed && desktopLayer != null && !desktopLayer.IsDisposed)
                LoadDesktopLayerImages(desktopLayer);
        });
    }
}
