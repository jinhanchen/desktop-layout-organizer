using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

internal static class IsolatedRunner
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,uint flags,uint access,IntPtr security);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool CloseDesktop(IntPtr desktop);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct Startup
    {
        public int cb;public string reserved,desktop,title;public int x,y,cx,cy,cols,rows,attrs,flags;
        public short show,cbReserved;public IntPtr reserved2,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo{public IntPtr process,thread;public uint pid,tid;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool CreateProcess(string app,StringBuilder cmd,IntPtr p,IntPtr t,bool inherit,uint flags,IntPtr env,string cwd,ref Startup si,out ProcessInfo pi);
    [DllImport("kernel32.dll")]private static extern uint WaitForSingleObject(IntPtr obj,uint ms);
    [DllImport("kernel32.dll")]private static extern bool GetExitCodeProcess(IntPtr process,out int code);
    [DllImport("kernel32.dll")]private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")]private static extern bool TerminateProcess(IntPtr handle,uint code);
    private static int Main(string[] args)
    {
        string name="GalleryQa"+Guid.NewGuid().ToString("N");
        var desktop=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x1FF,IntPtr.Zero);
        if(desktop==IntPtr.Zero)throw new System.ComponentModel.Win32Exception();
        try
        {
            var si=new Startup { cb=Marshal.SizeOf(typeof(Startup)),desktop="WinSta0\\"+name };
            string cwd=Path.GetDirectoryName(args[0]);
            var command=new StringBuilder("\""+args[0]+"\" \""+cwd+"\" "+(args.Length>1?args[1]:""));
            ProcessInfo pi;
            if(!CreateProcess(args[0],command,IntPtr.Zero,IntPtr.Zero,false,0,IntPtr.Zero,cwd,ref si,out pi))
                throw new System.ComponentModel.Win32Exception();
            try
            {
                if(WaitForSingleObject(pi.process,115000)!=0){TerminateProcess(pi.process,3);return 3;}
                int code; return GetExitCodeProcess(pi.process,out code)?code:4;
            }
            finally{CloseHandle(pi.thread);CloseHandle(pi.process);}
        }
        finally{CloseDesktop(desktop);}
    }
}
