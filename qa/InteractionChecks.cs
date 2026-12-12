using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class InteractionChecks
{
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd,int message,IntPtr wp,IntPtr lp);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd,IntPtr dc,uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window,int attr,out Rect r,int size);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd,int index);
    [StructLayout(LayoutKind.Sequential)] private struct Rect{public int L,T,R,B;}
    private static readonly List<string> result=new List<string>();

    internal static void Run(Organizer context,Form form,ScrollableControl gallery,OrganizerData data,List<string> launches,string output)
    {
        try
        {
            CheckSlowDesktop(context);
            var galleryNav=FrameQa.Children(form).OfType<Button>().Single(b=>b.AccessibleName=="格子管理");
            var homeNav=FrameQa.Children(form).OfType<Button>().Single(b=>b.AccessibleName=="首页");
            homeNav.PerformClick();FrameQa.Pump(220);
            Capture(form,Path.Combine(output,"home.png"));
            var settingsNav = FrameQa.Children(form).OfType<Button>().Single(b => b.AccessibleName == "设置");
            settingsNav.PerformClick();
            FrameQa.Pump(120);
            CheckSettingsCorners(form, output, "settings");
            var settingsSize = form.Size;
            form.Size = form.MinimumSize;
            FrameQa.Pump(100);
            CheckSettingsCorners(form, output, "settings-narrow");
            form.Size = settingsSize;
            var originalBounds = form.Bounds;
            var originalScreen = Screen.FromControl(form);
            int display = 0;
            foreach (var screen in Screen.AllScreens.Where(s => s.DeviceName != originalScreen.DeviceName))
            {
                form.Location = new Point(screen.WorkingArea.Left + 12, screen.WorkingArea.Top + 12);
                FrameQa.Pump(150);
                CheckSettingsCorners(form, output, "settings-display-" + (++display));
            }
            if (display > 0)
            {
                form.Location = originalBounds.Location;
                FrameQa.Pump(120);
                form.Bounds = originalBounds;
            }
            galleryNav.PerformClick();
            gallery.AutoScrollPosition=Point.Empty;
            FrameQa.Pump(220);
            Capture(form,Path.Combine(output,"gallery.png"));
            HoverChecks.Run(form, gallery, data, launches, output);
            VerifyIconGridSpacing(form,gallery,galleryNav,data,output);
            CollectionActionChecks.Run(output);
            AppearanceDeliveryChecks.Run(output);
            CardActionChecks.Run(output);
            ResizeChecks(form,gallery,homeNav,galleryNav,data,output);
            var originalSize=form.Size;
            var layoutNav=FrameQa.Children(form).OfType<Button>().Single(b=>b.AccessibleName=="布局");
            layoutNav.PerformClick();FrameQa.Pump(140);
            var saved=FrameQa.Children(form).OfType<ListBox>().Single(c=>c.AccessibleName=="已保存的布局");
            Verify(saved.Items.Cast<object>().Select(x=>x.ToString()).SequenceEqual(data.NamedLayouts.Select(n=>n.Name)),
                "layouts list has the original names and ordering");
            Capture(form,Path.Combine(output,"layouts.png"));
            if(saved.Items.Count>0)saved.SelectedIndex=0;
            form.Size=form.MinimumSize;FrameQa.Pump(140);
            Verify(!saved.HorizontalScrollbar && (GetWindowLong(saved.Handle,-16)&0x00100000)==0,"narrow layouts has no native horizontal scrollbar");
            Capture(form,Path.Combine(output,"narrow-layouts.png"));
            form.Size=originalSize;
            homeNav.PerformClick();layoutNav.PerformClick();FrameQa.Pump(180);
            if(saved.Items.Count>0)Verify(saved.SelectedIndex==0,"selected saved layout survives navigation");
            galleryNav.PerformClick();FrameQa.Pump(180);
            var accessible=Walk(gallery.AccessibilityObject,0).Where(x=>x!=null).ToList();
            File.WriteAllLines(Path.Combine(output,"accessible-inventory.txt"),accessible.Select(node=>node.Role+" "+node.Name+" "+node.Bounds));
            var names=accessible.Select(x=>x.Name).ToList();
            var expected=data.Groups.SelectMany(g=>g.Paths.Select(Organizer.ItemName)).GroupBy(n=>n).ToList();
            Verify(expected.All(g=>names.Count(n=>n==g.Key)>=g.Count()),"Accessible gallery exposes all " + expected.Sum(g=>g.Count())+" project names");
            var fixture=new OrganizerData{Groups={new Group{Name="点击测试"}}};
            var safe=Path.Combine(output,"qa-one-click.txt");
            File.WriteAllText(safe,"Disposable click test.");
            fixture.Groups[0].Paths.Add(safe);
            for(int i=0;i<60;i++) fixture.Groups[0].Paths.Add(Path.Combine(output,"test-"+i+".txt"));
            if(typeof(SettingsWindow).GetConstructors().All(ctor=>ctor.GetParameters().Length<7))
                throw new Exception("Missing injected launch boundary");
            using(var test=FrameQa.Create(context,fixture,()=>new DesktopView.DesktopItem[0]))
            {
                test.TopMost=true;test.Show();test.Activate();FrameQa.Pump(120);
                var nav=FrameQa.Children(test).OfType<Button>().Single(b=>b.AccessibleName=="格子管理");
                nav.PerformClick();FrameQa.Pump(180);
                var canvas=FrameQa.Children(test).OfType<ScrollableControl>().Single(c=>c.AccessibleName=="全部格子和项目");
                var item=Walk(canvas.AccessibilityObject,0).Single(n=>n.Name==Organizer.ItemName(safe));
                var bounds=item.Bounds;
                Verify(!bounds.IsEmpty && canvas.RectangleToScreen(canvas.ClientRectangle).IntersectsWith(bounds),"click test item has visible bounds");
                int previous=launches.Count;
                RealClick(test,new Point(bounds.Left+Math.Min(22,bounds.Width/3),bounds.Top+bounds.Height/2));
                Verify(launches.Count==previous+1 && launches.Last()==safe,"single native left press/release activates the chosen item exactly once");
                var screen=new Point(bounds.Left+20,bounds.Top+bounds.Height/2);
                var local=canvas.PointToClient(screen);
                FrameQa.SendMessage(canvas.Handle,0x201,new IntPtr(1),Pack(local));
                FrameQa.SendMessage(canvas.Handle,0x200,new IntPtr(1),Pack(new Point(local.X+25,local.Y+7)));
                FrameQa.SendMessage(canvas.Handle,0x200,new IntPtr(1),Pack(local));
                FrameQa.SendMessage(canvas.Handle,0x202,IntPtr.Zero,Pack(local));
                Verify(launches.Count==previous+1,"press, drag outside threshold, return and release suppresses launch");
                FrameQa.SendMessage(canvas.Handle,0x201,new IntPtr(1),Pack(local));
                FrameQa.SendMessage(canvas.Handle,0x20a,new IntPtr(-120<<16),Pack(screen));
                FrameQa.SendMessage(canvas.Handle,0x202,IntPtr.Zero,Pack(local));
                Verify(launches.Count==previous+1 && canvas.AutoScrollPosition.Y<0,"press then wheel then release only scrolls; no launch");
                CheckDetail(test,canvas,safe,launches);
                NarrowDetails(test,output,View.LargeIcon);
                FrameQa.Children(test).OfType<Button>().Single(b=>b.AccessibleName=="格子管理").PerformClick();
                fixture.Groups[0].ListDisplay=true; // Isolated in-memory fixture, matching a previously saved detail preference.
                CheckDetail(test,canvas,safe,launches);
                NarrowDetails(test,output,View.Details);
                CheckTitle(test);
            }
            var marker=Path.Combine(output,"LaunchMarker.exe");
            var events=Path.Combine(output,"launch-events.txt");
            int eventCount=File.Exists(events)?File.ReadAllLines(events).Length:0;
            var safeData=new OrganizerData{Groups={new Group{Name="系统启动测试",Paths={marker}}}};
            using(var test=FrameQa.Create(context,safeData,()=>new DesktopView.DesktopItem[0],false))
            {
                test.TopMost=true;test.Show();test.Activate();FrameQa.Pump(160);
                FrameQa.Children(test).OfType<Button>().Single(b=>b.AccessibleName=="格子管理").PerformClick();
                FrameQa.Pump(220);
                var pane=FrameQa.Children(test).OfType<ScrollableControl>().Single(c=>c.AccessibleName=="全部格子和项目");
                var node=Walk(pane.AccessibilityObject,0).Single(n=>n.Name==Organizer.ItemName(marker));
                RealClick(test,new Point(node.Bounds.Left+18,node.Bounds.Top+node.Bounds.Height/2));
                for(int wait=0;wait<25 && (!File.Exists(events)||File.ReadAllLines(events).Length==eventCount);wait++)FrameQa.Pump(60);
                FrameQa.Pump(200);
                Verify(File.Exists(events)&&File.ReadAllLines(events).Length==eventCount+1,"Windows shell launches only the disposable marker executable, exactly once");
            }
        }
        finally { File.WriteAllLines(Path.Combine(output,"interaction.txt"),result); }
    }

    private static void VerifyIconGridSpacing(Form form, ScrollableControl gallery, Button nav, OrganizerData data,string output)
    {
        var group = data.Groups.Single(g => g.Name == "我的应用");
        Walk(gallery.AccessibilityObject,0).Single(n => n.Name == "编辑「" + group.Name + "」").DoDefaultAction();
        FrameQa.Pump(180);
        var list = FrameQa.Children(form).OfType<ListView>().Single(c => c.Visible);
        Verify(list.View == View.LargeIcon && list.Items.Count == group.Paths.Count, "real group opens with all its items");
        var first = list.Items[0].GetBounds(ItemBoundsPortion.Icon);
        var lastLabel = list.Items[list.Items.Count-1].GetBounds(ItemBoundsPortion.Label);
        var host = list.Parent;
        while(host != null && host.Name != "collectionFrame") host = host.Parent;
        if(host == null) throw new Exception("Missing outer collection frame");
        // Measure from the outer paper surface to the painted glyph and label.
        var field = host.RectangleToScreen(host.ClientRectangle);
        var firstOnScreen = list.RectangleToScreen(first);
        var lastOnScreen = list.RectangleToScreen(lastLabel);
        int top = firstOnScreen.Top-field.Top, bottom = field.Bottom-lastOnScreen.Bottom;
        var cells = list.Items.Cast<ListViewItem>().Select(i=>i.GetBounds(ItemBoundsPortion.Icon)).ToList();
        int cols = cells.Count(r => r.Top == first.Top), rows = cells.Select(r=>r.Top).Distinct().Count();
        result.Add("real icon layout "+cols+" columns, "+rows+" rows, top="+top+" bottom="+bottom+" outer="+field.Size);
        Capture(form, Path.Combine(output,"collection-grid.png"));
        Verify(top>=24 && bottom>=12 && Math.Abs(bottom-top)<42 && list.ClientRectangle.Contains(lastLabel), "normal-sized grid has balanced insets and the last item is fully visible");
        var size=form.Size;
        form.Size=form.MinimumSize; FrameQa.Pump(120);
        list.EnsureVisible(list.Items.Count-1); FrameQa.Pump(80);
        Verify(list.ClientRectangle.Contains(list.Items[list.Items.Count-1].GetBounds(ItemBoundsPortion.Label)), "scrolling a small viewport reveals the last app");
        list.EnsureVisible(0); FrameQa.Pump(60);
        var query=FrameQa.Children(form).OfType<TextBox>().Single(t=>t.Visible);
        query.Text="Microsoft Edge"; FrameQa.Pump(60);
        Verify(list.Items.Count==1 && list.ClientRectangle.Contains(list.Items[0].GetBounds(ItemBoundsPortion.Label)), "single filtered result stays visible");
        query.Text="no-such-app-qa-spacing"; FrameQa.Pump(60);
        Verify(list.Items.Count==0, "empty filter has no ghost items");
        query.Clear();form.Size=size;FrameQa.Pump(120);
        nav.PerformClick();FrameQa.Pump(100);
        var smallGroup=data.Groups.First(g=>g.Paths.Count>=8 && g.Paths.Count<=12 && !g.ListDisplay);
        Walk(gallery.AccessibilityObject,0).Single(n=>n.Name=="编辑「"+smallGroup.Name+"」").DoDefaultAction();
        FrameQa.Pump(100);
        var twoRows=list.Items.Cast<ListViewItem>().Select(i=>i.GetBounds(ItemBoundsPortion.Icon)).ToArray();
        var firstShort=list.RectangleToScreen(twoRows[0]);
        var labels=list.Items.Cast<ListViewItem>().Select(i=>list.RectangleToScreen(i.GetBounds(ItemBoundsPortion.Label)));
        int shortTop=firstShort.Top-field.Top, shortBottom=field.Bottom-labels.Max(r=>r.Bottom);
        Verify(twoRows.Select(r=>r.Top).Distinct().Count()==2 && Math.Abs(shortBottom-shortTop)<50,
            "two unfiltered rows are balanced: top="+shortTop+" bottom="+shortBottom);
        nav.PerformClick();FrameQa.Pump(100);
    }

    private static void CheckDetail(SettingsWindow test,ScrollableControl gallery,string safe,List<string> launches)
    {
        gallery.AutoScrollPosition=Point.Empty;FrameQa.Pump(100);
        var manage=Walk(gallery.AccessibilityObject,0).Single(n=>n.DefaultAction=="编辑");
        RealClick(test,new Point(manage.Bounds.Left+10,manage.Bounds.Top+manage.Bounds.Height/2));
        var list=FrameQa.Children(test).OfType<ListView>().Single(c=>c.Visible);
        var first=list.Items[0].GetBounds(ItemBoundsPortion.Icon);
        var second=list.Items[1].GetBounds(ItemBoundsPortion.Icon);
        int count=launches.Count;
        var a=list.PointToScreen(new Point(first.Left+first.Width/2,first.Top+first.Height/2));
        var original=test.Location;
        result.Add("detail native click target A="+a+" index="+(list.GetItemAt(list.PointToClient(a).X,list.PointToClient(a).Y)==list.Items[0])+" current modifiers="+Control.ModifierKeys);
        list.MouseDown+=delegate(object s,MouseEventArgs e){result.Add("detail down "+e.Location+" button="+e.Button+" clicks="+e.Clicks+" modifiers="+Control.ModifierKeys);};
        list.MouseUp+=delegate(object s,MouseEventArgs e){result.Add("detail up "+e.Location+" button="+e.Button+" modifiers="+Control.ModifierKeys);};
        list.ItemDrag+=delegate{result.Add("detail drag event");};
        list.LostFocus+=delegate{result.Add("detail lost focus");};
        // WinForms ListView synthesizes MouseUp from the desktop mouse position, ignoring lParam.
        // Align this hidden fixture's item below the isolated desktop's fixed cursor without moving the cursor.
        var fixedPoint=Control.MousePosition;
        test.Location=new Point(test.Left+fixedPoint.X-a.X,test.Top+fixedPoint.Y-a.Y);
        FrameQa.Pump(100);
        LocalRowClick(list,fixedPoint,false);
        result.Add("detail after injected="+launches.Count+" selected="+list.SelectedItems.Count+" expected="+(count+1));
        Verify(launches.Count==count+1&&launches.Last()==safe,"detail list single left click opens the chosen entry exactly once");
        var b=list.PointToScreen(new Point(second.Left+second.Width/2,second.Top+second.Height/2));
        test.Location=new Point(test.Left+fixedPoint.X-b.X,test.Top+fixedPoint.Y-b.Y);
        FrameQa.Pump(100);
        LocalRowClick(list,fixedPoint,true);
        Verify(launches.Count==count+1&&list.SelectedItems.Count==2,"Ctrl-click selects a second detail entry without launching");
        test.Location=original;FrameQa.Pump(140);
    }

    internal static void LocalRowClick(Control control,Point point,bool ctrl)
    {
        var old=new byte[256];GetKeyboardState(old);
        var state=(byte[])old.Clone();
        state[0x11]=state[0xA2]=(byte)(ctrl?0x80:0);
        IntPtr lp=Pack(control.PointToClient(point));
        try
        {
            SetKeyboardState(state);
            PostMessage(control.Handle,0x201,new IntPtr(ctrl?9:1),lp);
            PostMessage(control.Handle,0x202,new IntPtr(ctrl?8:0),lp);
            FrameQa.Pump(160);
        }
        finally{SetKeyboardState(old);}
    }

    private static void NarrowDetails(SettingsWindow test,string output,View mode)
    {
        var size=test.Size;
        test.Size=test.MinimumSize;FrameQa.Pump(210);
        var list=FrameQa.Children(test).OfType<ListView>().Single(c=>c.Visible);
        Verify(list.View==mode && list.Items.Count==61,"narrow detail keeps all 61 fixture entries in "+mode);
        list.EnsureVisible(0); FrameQa.Pump(100);
        var first=list.Items[0];
        var icon=first.GetBounds(ItemBoundsPortion.Icon);
        var text=first.GetBounds(ItemBoundsPortion.Label);
        Verify(icon.Width>0 && icon.Height>0 && text.Width>0 && text.Height>0 &&
            list.ClientRectangle.Contains(icon) && list.ClientRectangle.Contains(text),
            "first "+mode+" entry icon and full name fit viewport; icon="+icon+" name="+text+" viewport="+list.ClientRectangle);
        var captions=new[]{"返回格子管理","图标显示模式","列表显示模式"};
        var controls=FrameQa.Children(test).OfType<Button>().Where(c=>c.Visible && captions.Contains(c.AccessibleName)).ToList();
        var modes=controls.Where(b=>b.AccessibleName.EndsWith("显示模式")).ToList();
        Verify(controls.Count==3 && controls.Select(m=>m.PointToScreen(Point.Empty).Y).Distinct().Count()==1 &&
            modes.Count==2 && Math.Abs(modes[0].Width-modes[1].Width)<=2,
            "back fits alongside the two equal view controls on one row");
        var clipped=new List<string>();
        foreach(var button in FrameQa.Children(test).OfType<Button>().Where(c=>c.Visible))
        {
            var rect=button.RectangleToScreen(button.ClientRectangle);
            for(var parent=button.Parent;parent!=null;parent=parent.Parent)
            {
                var allowed=Rectangle.Inflate(parent.RectangleToScreen(parent.ClientRectangle),1,1);
                if(!allowed.Contains(rect)){clipped.Add(button.Text+" by "+parent.GetType().Name+" button="+rect+" clip="+allowed);break;}
            }
        }
        var panes=FrameQa.Children(test).OfType<ScrollableControl>().Where(c=>c.Visible).ToList();
        Verify(panes.All(p=>!p.HorizontalScroll.Visible && !p.VerticalScroll.Visible),"narrow detail toolbar and containers have no extra scrollbar");
        Capture(test,Path.Combine(output,mode==View.Details?"narrow-details.png":"narrow-icons.png"));
        Verify(clipped.Count==0,"narrow buttons fit all containing controls: "+string.Join("; ",clipped));
        test.Size=size;FrameQa.Pump(130);
    }

    private static void ResizeChecks(Form form,ScrollableControl gallery,Button home,Button galleryButton,OrganizerData data,string output)
    {
        var size=form.Size;
        foreach(int width in new[]{1410,1280,1410})
        {
            form.Size=new Size(width,size.Height);FrameQa.Pump(140);
            home.PerformClick();FrameQa.Pump(80);
            galleryButton.PerformClick();FrameQa.Pump(100);
            foreach(var pane in FrameQa.Children(form).OfType<ScrollableControl>().Where(c=>c.Visible))
                Verify(!pane.HorizontalScroll.Visible,"No horizontal scrollbar at "+width+" "+pane.GetType().Name);
            int bars=FrameQa.Children(form).OfType<ScrollableControl>().Count(c=>c.Visible && c.VerticalScroll.Visible);
            Verify(bars==1,"exactly one gallery vertical scrollbar at width="+width+" actual="+bars);
            var entries=Walk(gallery.AccessibilityObject,0).Where(n=>n.DefaultAction=="打开").ToList();
            var viewport=gallery.RectangleToScreen(gallery.ClientRectangle);
            var expected=data.Groups.SelectMany(g=>g.Paths.Select(Organizer.ItemName)).ToList();
            Verify(entries.Count==expected.Count && entries.All(c=>c.Bounds.Width>0 && c.Bounds.Left>=viewport.Left && c.Bounds.Right<=viewport.Right),
                "whole gallery inventory remains within horizontal viewport at width="+width);
            Capture(form,Path.Combine(output,"roundtrip-"+width+".png"));
        }
        form.Size=size;FrameQa.Pump(100);
    }

    private static void CheckBareCaption(Button button, bool expectRed)
    {
        using (var background = new Bitmap(button.Width, button.Height))
        using (var rendered = new Bitmap(button.Width, button.Height))
        {
            var paintUnder = typeof(SettingsWindow).GetMethod("PaintUnder",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            using (var graphics = Graphics.FromImage(background))
                paintUnder.Invoke(null, new object[] { button, graphics, button.ClientRectangle });
            button.DrawToBitmap(rendered, button.ClientRectangle);
            bool hasInk = false, hasRed = false, outside = false;
            var symbol = Rectangle.Inflate(button.ClientRectangle, -button.Width / 4, -button.Height / 6);
            for (int y = 0; y < button.Height; y++)
                for (int x = 0; x < button.Width; x++)
                {
                    var px = rendered.GetPixel(x, y);
                    if (px.ToArgb() == background.GetPixel(x, y).ToArgb()) continue;
                    if (!symbol.Contains(x, y)) outside = true;
                    hasInk = true;
                    if (px.R > px.G + 50) hasRed = true;
                }
            Verify(hasInk && !outside && hasRed == expectRed,
                button.AccessibleName + " paints only the glyph over the title bar; close hover=" + expectRed);
        }
    }

    private static void CheckTitle(Form form)
    {
        var titleButtons=FrameQa.Children(form).OfType<Button>().Where(b=>b.Visible&&
            (b.AccessibleName=="最小化"||b.AccessibleName=="最大化"||b.AccessibleName=="关闭"||b.AccessibleName=="还原")).ToList();
        result.Add("Caption buttons: "+string.Join(",",titleButtons.Select(b=>b.AccessibleName+" "+b.Bounds)));
        var max=titleButtons.FirstOrDefault(b=>b.AccessibleName=="最大化");
        var min=titleButtons.FirstOrDefault(b=>b.AccessibleName=="最小化");
        var close=titleButtons.FirstOrDefault(b=>b.AccessibleName=="关闭");
        Verify(max!=null&&min!=null&&close!=null,"three actual client area caption controls are exposed");
        Verify(min.Left<max.Left && max.Left<close.Left,"caption buttons run minimize, maximize, close from left to right");
        var origin=form.PointToScreen(Point.Empty);
        if (!SystemInformation.HighContrast)
        {
            int top = origin.Y + 1;
            var edgePoints = new[] { new Point(origin.X + 1, top), new Point(origin.X + form.ClientSize.Width / 2, top),
                new Point(origin.X + form.ClientSize.Width - 2, top) };
            var hits = edgePoints.Select(p => FrameQa.SendMessage(form.Handle, 0x84, IntPtr.Zero, Pack(p)).ToInt32());
            Verify(hits.SequenceEqual(new[] { 13, 12, 14 }), "restored top corners and edge retain resize hit targets");
            foreach (var button in titleButtons) CheckBareCaption(button, false);
            FrameQa.SendMessage(close.Handle, 0x200, IntPtr.Zero, Pack(new Point(close.Width / 2, close.Height / 2)));
            CheckBareCaption(close, true);
            FrameQa.SendMessage(close.Handle, 0x2a3, IntPtr.Zero, IntPtr.Zero);
            CheckBareCaption(close, false);
        }
        Point drag=Point.Empty;
        for(int y=6;y<70&&drag.IsEmpty;y+=4)
            for(int x=form.ClientSize.Width/4;x<form.ClientSize.Width*2/3 && drag.IsEmpty;x+=35)
            {
                var screen=new Point(origin.X+x,origin.Y+y);
                var hit=FrameQa.SendMessage(form.Handle,0x84,IntPtr.Zero,Pack(screen)).ToInt32();
                if(hit==2)drag=screen;
            }
        Verify(!drag.IsEmpty,"blank titlebar reports a native caption hit for dragging and double-click");
        Point edge=Point.Empty;
        for(int y=form.Bottom-2;y>form.Bottom-19 && edge.IsEmpty;y--)
            for(int x=form.Right-2;x>form.Right-19 && edge.IsEmpty;x--)
                if(FrameQa.SendMessage(form.Handle,0x84,IntPtr.Zero,Pack(new Point(x,y))).ToInt32()==17)edge=new Point(x,y);
        Verify(!edge.IsEmpty,"lower right window edge exposes native resize hit");
        FrameQa.SendMessage(form.Handle,0xA3,new IntPtr(2),Pack(drag)); FrameQa.Pump(240);
        Verify(form.WindowState==FormWindowState.Maximized,"double-click on a caption hit maximizes the window");
        var monitor = Screen.FromControl(form);
        var maximizedClient = form.RectangleToScreen(form.ClientRectangle);
        Verify(maximizedClient.Top == monitor.WorkingArea.Top || maximizedClient.Top == monitor.Bounds.Top,
            "maximized header starts at the visible top edge");
        var cornerPoint = new Point(maximizedClient.Right - 1, maximizedClient.Top);
        Verify(close.RectangleToScreen(close.ClientRectangle).Contains(cornerPoint) &&
            new[] { min, max, close }.All(b => b.RectangleToScreen(b.ClientRectangle).Top == maximizedClient.Top),
            "maximized caption targets extend to the top and the close target reaches the screen corner");
        ClickButton(form,max);
        Verify(form.WindowState==FormWindowState.Normal,"caption restore returns to the original window state");
        ClickButton(form,max);
        Verify(form.WindowState==FormWindowState.Maximized,"caption maximize button works");
        ClickButton(form,min);
        Verify(form.WindowState==FormWindowState.Minimized,"caption minimize button works");
        form.WindowState=FormWindowState.Normal;form.Activate();FrameQa.Pump(250);
        ClickButton(form,close);
        Verify(form.IsDisposed||!form.Visible,"caption close completes");
    }
    private static void ClickButton(Form form,Control button)
    {RealClick(form,button.PointToScreen(new Point(button.Width/2,button.Height/2)));FrameQa.Pump(200);}

    internal static void RealClick(Form form,Point point)
    {
        Control window=form;
        while(true)
        {
            Control next=window.GetChildAtPoint(window.PointToClient(point),GetChildAtPointSkip.Invisible);
            if(next==null)break;
            window=next;
        }
        IntPtr hwnd=window.Handle;
        var local=window.PointToClient(point);
        FrameQa.SendMessage(hwnd,0x200,IntPtr.Zero,Pack(local));
        FrameQa.SendMessage(hwnd,0x201,new IntPtr(1),Pack(local));
        FrameQa.SendMessage(hwnd,0x202,IntPtr.Zero,Pack(local));
        FrameQa.Pump(80);
    }

    private static IEnumerable<AccessibleObject> Walk(AccessibleObject node,int depth)
    {
        yield return node;
        if(depth>7)yield break;
        for(int i=0;i<node.GetChildCount();i++)
        {
            var child=node.GetChild(i);
            if(child!=null)foreach(var nested in Walk(child,depth+1))yield return nested;
        }
    }
    private static IntPtr Pack(Point p){return new IntPtr((p.X&0xffff)|(p.Y<<16));}
    private static void Verify(bool ok,string description)
    {
        result.Add((ok?"PASS ":"FAIL ")+description);
        if(!ok) throw new InvalidOperationException(description);
    }

    private static void CheckSlowDesktop(Organizer context)
    {
        int calls = 0, readerThread = 0;
        int uiThread = Thread.CurrentThread.ManagedThreadId;
        using (var started = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (var panel = FrameQa.Create(context, new OrganizerData(), delegate {
            readerThread = Thread.CurrentThread.ManagedThreadId;
            int request = Interlocked.Increment(ref calls);
            if (request == 1) { started.Set(); release.WaitOne(3000); }
            return Enumerable.Range(0, request).Select(index => new DesktopView.DesktopItem {
                Path = "inventory-" + index, Name = "Inventory " + index }).ToArray();
        }))
        {
            panel.Show();
            FrameQa.Pump(45);
            try
            {
                Verify(started.WaitOne(500) && readerThread != uiThread, "opening the manager reads slow Explorer inventory on a separate thread");
                FrameQa.Children(panel).OfType<Button>().Single(b => b.AccessibleName == "设置").PerformClick();
                Verify(FrameQa.Children(panel).Any(c => c.Visible && c.Text == "自动保存当前布局"),
                    "settings accepts input before Explorer returns");
                panel.RefreshDesktop();
                panel.RefreshDesktop();
            }
            finally { release.Set(); }
            FrameQa.Children(panel).OfType<Button>().Single(b => b.AccessibleName == "首页").PerformClick();
            var time = System.Diagnostics.Stopwatch.StartNew();
            while (time.ElapsedMilliseconds < 2500 && !FrameQa.Children(panel).Any(c => c.Visible && c.Text == "2 个项目待收纳"))
                FrameQa.Pump(10);
            Verify(calls == 2 && FrameQa.Children(panel).Any(c => c.Visible && c.Text == "2 个项目待收纳"),
                "repeated refreshes coalesce and the latest inventory reaches the overview");
        }

        using (var started = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        {
            int reads = 0;
            var reader = new DesktopInventoryReader(delegate {
                Interlocked.Increment(ref reads);
                started.Set();
                release.WaitOne(3000);
                return new[] { new DesktopView.DesktopItem { Path = "reopened-item", Name = "Reopened" } };
            });
            var screen = Screen.PrimaryScreen;
            using (var first = new SettingsWindow(context, new List<Group>(), reader, null, true, false, null, screen))
            {
                first.Show();
                FrameQa.Pump(30);
                Verify(started.WaitOne(500), "desktop read starts before closing the first panel");
                first.Close();
            }
            using (var reopened = new SettingsWindow(context, new List<Group>(), reader, null, true, false, null, screen))
            {
                reopened.Show();
                FrameQa.Pump(30);
                release.Set();
                var time = System.Diagnostics.Stopwatch.StartNew();
                while (time.ElapsedMilliseconds < 2500 && !FrameQa.Children(reopened).Any(c => c.Visible && c.Text == "1 个项目待收纳"))
                    FrameQa.Pump(10);
                Verify(reads == 1 && FrameQa.Children(reopened).Any(c => c.Visible && c.Text == "1 个项目待收纳"),
                    "closing and reopening the manager reuses the in-flight read and publishes to the new window");
            }
        }
    }

    private static void CheckSettingsCorners(Form form, string directory, string name)
    {
        var options = FrameQa.Children(form).OfType<CheckBox>().Where(box => box.Visible).ToArray();
        Verify(options.Length == 4 && options.Count(box => box.Text == "自动保存当前布局") == 1,
            "settings shows the auto-save switch alongside the three existing options");
        var save = FrameQa.Children(form).OfType<Button>().Single(b => b.Visible && b.Text == "保存设置");
        var panel = options[0].Parent.Parent;
        var page = panel.Parent;
        var bounds = panel.RectangleToScreen(panel.ClientRectangle);
        Verify(panel.ClientRectangle.Contains(panel.RectangleToClient(save.RectangleToScreen(save.ClientRectangle))) &&
            options.All(box => panel.ClientRectangle.Contains(panel.RectangleToClient(box.RectangleToScreen(box.ClientRectangle)))),
            "settings options and save button fit within the card");
        var file = Path.Combine(directory, name + ".png");
        var imageBounds = Capture(form, file);
        var visible = page.RectangleToScreen(page.ClientRectangle);
        var screenBounds = Screen.FromControl(form).Bounds;
        int dpi = Platform.ReadTopology().Displays.Single(m => m.Bounds == screenBounds).Dpi;
        int inset = (int)Math.Ceiling(12 * dpi / 96f);
        result.Add(name + " display DPI=" + dpi);
        using (var pixels = new Bitmap(file))
        {
            int tested = 0;
            foreach (bool right in new[] { false, true })
            foreach (bool bottom in new[] { false, true })
            {
                int signX = right ? -1 : 1, signY = bottom ? -1 : 1;
                var tip = new Point(right ? bounds.Right - 1 : bounds.Left, bottom ? bounds.Bottom - 1 : bounds.Top);
                var inner = new Point(tip.X + inset * signX, tip.Y + inset * signY);
                if (!visible.Contains(tip) || !visible.Contains(inner)) continue;
                var corner = pixels.GetPixel(tip.X + signX - imageBounds.X, tip.Y + signY - imageBounds.Y);
                var fill = pixels.GetPixel(inner.X - imageBounds.X, inner.Y - imageBounds.Y);
                Verify(Math.Abs(corner.R-fill.R) + Math.Abs(corner.G-fill.G) + Math.Abs(corner.B-fill.B) > 16,
                    name + " rounded " + (bottom ? "bottom" : "top") + "-" + (right ? "right" : "left") + " reveals the backdrop");
                tested++;
            }
            Verify(tested >= 2, "settings card exposes its upper corners at this size");
        }
    }

    internal static Rectangle Capture(Form form,string path)
    {
        var rect=form.Bounds;
        Rect frame;
        if(DwmGetWindowAttribute(form.Handle,9,out frame,Marshal.SizeOf(typeof(Rect)))==0)
            rect=Rectangle.FromLTRB(frame.L,frame.T,frame.R,frame.B);
        Rect raw;
        GetWindowRect(form.Handle,out raw);
        using(var source=new Bitmap(raw.R-raw.L,raw.B-raw.T,PixelFormat.Format24bppRgb))
        using(var g=Graphics.FromImage(source))
        {
            var dc=g.GetHdc();
            try{if(!PrintWindow(form.Handle,dc,2))throw new Exception("PrintWindow failed on isolated desktop");}
            finally{g.ReleaseHdc(dc);}
            var region=Rectangle.Intersect(new Rectangle(0,0,source.Width,source.Height),new Rectangle(rect.Left-raw.L,rect.Top-raw.T,rect.Width,rect.Height));
            using(var bitmap=source.Clone(region,PixelFormat.Format24bppRgb))
            bitmap.Save(path,ImageFormat.Png);
              return new Rectangle(raw.L + region.X, raw.T + region.Y, region.Width, region.Height);
        }
    }
}
