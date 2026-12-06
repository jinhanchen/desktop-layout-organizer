using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;

internal static class FrameQa
{
    [DllImport("user32.dll")] internal static extern IntPtr SendMessage(IntPtr window,int msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr hwnd,IntPtr rect,IntPtr region,int flags);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr obj,int info,System.Text.StringBuilder buffer,int cap,out uint needed);
    private static readonly List<string> report = new List<string>();
    private static readonly List<string> raw = new List<string>();
    private static int paints;
    private static readonly List<PaintCounter> observers=new List<PaintCounter>();
    private static readonly List<string> launches=new List<string>();
    private static readonly CultureInfo culture=CultureInfo.InvariantCulture;

    [STAThread] private static int Main(string[] args)
    {
        string outdir=args[0];
        try
        {
            var desktopName=new System.Text.StringBuilder(256);uint needed;
            GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,desktopName,512,out needed);
            if(!desktopName.ToString().StartsWith("GalleryQa"))throw new Exception("Refusing execution outside isolated QA desktop");
            report.Add("isolated desktop="+desktopName);
            Application.ThreadException += delegate(object source, ThreadExceptionEventArgs error) {
                File.WriteAllText(Path.Combine(outdir,"benchmark.txt"), "FAIL UI thread " + error.Exception);
                Environment.Exit(5);
            };
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DesktopLayoutOrganizer","layout.xml");
            bool synthetic=Environment.GetEnvironmentVariable("DESKTOP_ORGANIZER_QA_FIXTURE")=="synthetic";
            string before=synthetic ? null : Hash(path);
            var data=synthetic ? SyntheticGroups(outdir) : new DataFile(path).Load();
            var empty=new OrganizerData { UsageDates=data.UsageDates,NamedLayouts=data.NamedLayouts };
            DesktopView.DesktopItem[] desktop;
            if(synthetic) desktop=new DesktopView.DesktopItem[0];
            else try{using(var view=DesktopView.Connect()) desktop=view.Items(view.ListCount());}
            catch
            {
                var roots=new[]{Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)};
                desktop=roots.SelectMany(Directory.EnumerateFileSystemEntries).Select(p=>new DesktopView.DesktopItem { Path=p, Name=Organizer.ItemName(p) }).ToArray();
            }
            Func<DesktopView.DesktopItem[]> read=()=>desktop;
            using(var context=new Organizer(null,empty,null,true))
            using(var form=Create(context,data,read))
            {
                var original=form.Size;
                form.StartPosition=FormStartPosition.Manual;
                form.ClientSize=new Size(1280,900);
                var work=Screen.FromPoint(Cursor.Position).WorkingArea;
                form.Location=new Point(work.Left+(work.Width-form.Width)/2,work.Top+(work.Height-form.Height)/2);
                form.TopMost=true; form.Show(); form.Activate(); Pump(170);
                var names=new[]{"首页","格子管理","布局","设置"};
                var buttons=names.ToDictionary(name=>name,name=>Children(form).OfType<Button>().Single(b=>b.AccessibleName==name));
                foreach(string name in names){buttons[name].PerformClick(); Finish(form);}
                buttons["格子管理"].PerformClick(); Finish(form);
                var gallery=Children(form).OfType<ScrollableControl>().Single(c=>c.AccessibleName=="全部格子和项目");
                var wait=Stopwatch.StartNew();
                var iconQueue=form.GetType().GetField("waitingIcons",BindingFlags.Instance|BindingFlags.NonPublic);
                if (iconQueue!=null)
                    while(((IDictionary)iconQueue.GetValue(form)).Count>0 && wait.ElapsedMilliseconds<35000) Pump(20);
                Pump(700);
                foreach(var c in new Control[]{form}.Concat(Children(form)).Where(c=>c.IsHandleCreated))
                    observers.Add(new PaintCounter(c.Handle));
                report.Add("groups="+data.Groups.Count+" items="+data.Groups.Sum(g=>g.Paths.Count)+" size="+form.ClientSize+" dpi="+form.CreateGraphics().DpiX+" viewport="+gallery.ClientSize);
                raw.Add("workload,index,paintMs,presentedMs,paints,offsetBefore,offsetAfter");
                var wheelPaint=new List<double>(); var wheelPresented=new List<double>();
                bool bench=args.Length<2 || args[1]!="interaction-only";
                int missed=0, changed=0;
                Point wheel=gallery.PointToScreen(new Point(gallery.ClientSize.Width/2,gallery.ClientSize.Height/2));
                IntPtr wp=new IntPtr((wheel.X&0xffff)|(wheel.Y<<16));
                gallery.AutoScrollPosition=Point.Empty; Finish(form);
                for(int i=0;bench && i<60;i++)
                {
                    int direction=(i/5)%2==0 ? -1 : 1;
                    int y=-gallery.AutoScrollPosition.Y;
                    int count=paints;
                    var watch=Stopwatch.StartNew();
                    SendMessage(gallery.Handle,0x020a,new IntPtr(direction*120<<16),wp);
                    Finish(form);
                    double ms=watch.Elapsed.TotalMilliseconds;
                    DwmFlush(); double present=watch.Elapsed.TotalMilliseconds;
                    int after=-gallery.AutoScrollPosition.Y;
                    if(i<10) continue;
                    if(count==paints) missed++;
                    if(after!=y) changed++;
                    wheelPaint.Add(ms); wheelPresented.Add(present);
                    Log("wheel",i,ms,present,paints-count,y,after);
                }
                if(bench && (changed<45 || missed>5)) throw new Exception("Wheel did not scroll/paint: changed="+changed+" skipped="+missed);
                if(bench) Stats("wheel",wheelPaint,wheelPresented);
                string[] cycle={"首页","格子管理","布局","设置","格子管理","首页","设置","布局"};
                var navPaint=new List<double>();var navPresented=new List<double>();
                missed=0;
                for(int i=0;bench && i<40;i++)
                {
                    var b=buttons[cycle[i%cycle.Length]]; int count=paints;
                    var watch=Stopwatch.StartNew();
                    SendMessage(b.Handle,0x00f5,IntPtr.Zero,IntPtr.Zero); // BM_CLICK follows the real Button click.
                    Finish(form);
                    double ms=watch.Elapsed.TotalMilliseconds;
                    DwmFlush(); double present=watch.Elapsed.TotalMilliseconds;
                    if(i<8) continue;
                    if(count==paints)missed++;
                    navPaint.Add(ms);navPresented.Add(present);Log("nav-"+b.Text,i,ms,present,paints-count,-1,-1);
                }
                if(missed>2)throw new Exception("Navigation repaint missing: "+missed);
                if(bench)Stats("navigation",navPaint,navPresented);
                buttons["格子管理"].PerformClick(); Finish(form);
                foreach(var ob in observers) ob.Detach();
                observers.Clear();
                if(args.Length>1 && args[1].StartsWith("interaction"))
                {
                    form.Size=original;
                    form.Location=new Point(work.Left+(work.Width-form.Width)/2,work.Top+(work.Height-form.Height)/2);
                    Pump(260);
                    InteractionChecks.Run(context,form,gallery,data,launches,outdir);
                }
            }
            if(!synthetic && before!=Hash(path)) throw new Exception("layout.xml changed");
            report.Add(synthetic ? "PASS synthetic fixture" : "PASS original layout preserved");
            File.WriteAllLines(Path.Combine(outdir,"benchmark.txt"),report); File.WriteAllLines(Path.Combine(outdir,"frames.csv"),raw);
            return 0;
        }
        catch(Exception ex)
        {
            report.Add("FAIL "+ex); File.WriteAllLines(Path.Combine(outdir,"benchmark.txt"),report);
            File.WriteAllLines(Path.Combine(outdir,"frames.csv"),raw);return 1;
        }
    }
    private static OrganizerData SyntheticGroups(string directory)
    {
        var data=new OrganizerData();
        string folder=Directory.CreateDirectory(Path.Combine(directory,"fixture")).FullName;
        int[] counts={33,10,7,3,11,10,9,6,10};
        for(int g=0;g<counts.Length;g++)
        {
            var group=new Group{Name=g==0?"我的应用":"测试格子 "+g};
            for(int i=0;i<counts[g];i++)
            {
                string name=g==0 && i==1?"Microsoft Edge":"示例 "+g+"-"+i;
                string file=Path.Combine(folder,name+".txt");
                File.WriteAllText(file,name);
                group.Paths.Add(file);
            }
            data.Groups.Add(group);
        }
        data.NamedLayouts.Add(new NamedLayout{Name="外接屏"});
        data.NamedLayouts.Add(new NamedLayout{Name="笔记本"});
        return data;
    }

    internal static SettingsWindow Create(Organizer ctx,OrganizerData data,Func<DesktopView.DesktopItem[]> read,bool inject=true)
    {
        var ctor=typeof(SettingsWindow).GetConstructors()
            .OrderByDescending(c=>c.GetParameters().Length).First();
        var args=new List<object>{ctx,data.Groups,read,(bool?)data.StartWithWindows,data.AdaptiveLayout,data.HideGroupedIcons};
        if(ctor.GetParameters().Length==7) args.Add(inject?(Action<string>)(s=>launches.Add(s)):null);
        return (SettingsWindow)ctor.Invoke(args.ToArray());
    }
    private static void Log(string name,int index,double app,double total,int frames,int before,int after)
    {
        raw.Add(string.Join(",",name,index.ToString(),app.ToString("F3",culture),total.ToString("F3",culture),frames.ToString(),before.ToString(),after.ToString()));
    }
    private static double Q(IList<double> values,double fraction) { return values.OrderBy(x=>x).ElementAt((int)Math.Ceiling(values.Count*fraction)-1); }
    private static void Stats(string name,IList<double> app,IList<double> present)
    {
        report.Add(string.Format(culture,"{0} n={1}, input-to-painted p50={2:F2}ms p95={3:F2}ms, input-through-DwmFlush p50={4:F2}ms p95={5:F2}ms",
            name,app.Count,Q(app,.50),Q(app,.95),Q(present,.50),Q(present,.95)));
    }
    private static void Finish(Form f)
    {
        Application.DoEvents(); RedrawWindow(f.Handle,IntPtr.Zero,IntPtr.Zero,0x100|0x80); GdiFlush();
    }
    private sealed class PaintCounter:NativeWindow
    {
        internal PaintCounter(IntPtr hwnd){AssignHandle(hwnd);}
        protected override void WndProc(ref Message m){if(m.Msg==0xF)paints++;base.WndProc(ref m);}
        internal void Detach(){ReleaseHandle();}
    }
    internal static IEnumerable<Control> Children(Control c)
    {foreach(Control a in c.Controls){yield return a;foreach(var b in Children(a))yield return b;}}
    internal static void Pump(int ms){var t=Stopwatch.StartNew();do{Application.DoEvents();Thread.Sleep(6);}while(t.ElapsedMilliseconds<ms);}
    private static string Hash(string p){using(var s=File.OpenRead(p))using(var h=SHA256.Create())return Convert.ToBase64String(h.ComputeHash(s));}
}
