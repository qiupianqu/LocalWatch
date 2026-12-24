using System;
using System.Runtime.InteropServices;

namespace LocalWatch {
    internal static class Displays {
        public const string UuActive="UU 虚拟屏已启用";
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Adapter {
            public int size;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string device;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string name;
            public int flags;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string id;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string key;
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct MonitorInfo {
            public int size;
            public int left,top,right,bottom,workLeft,workTop,workRight,workBottom,flags;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string device;
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode,Pack=1)]
        struct Panel {
            public IntPtr handle;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string description;
        }
        delegate bool Visitor(IntPtr h, IntPtr dc, IntPtr rect, IntPtr data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool EnumDisplayDevices(string name,int i,ref Adapter a,int flags);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
        [DllImport("user32.dll")]
        static extern bool EnumDisplayMonitors(IntPtr dc,IntPtr rect,Visitor visitor,IntPtr data);
        [DllImport("dxva2.dll")]
        static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr h,out uint n);
        [DllImport("dxva2.dll")]
        static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr h,uint n,[Out] Panel[] panels);
        [DllImport("dxva2.dll")]
        static extern bool DestroyPhysicalMonitors(uint n,[In] Panel[] panels);
        [DllImport("dxva2.dll")]
        static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h,byte code,IntPtr type,out uint value,out uint max);
        static bool Virtual(string name) {
            return name.Contains("virtual") || name.Contains("gameviewer") || name.Contains("indirect display") ||
                name.Contains("remote display") || name.Contains("虚拟");
        }
        public static string VirtualStatus() {
            bool seen=false,active=false,installed=false;
            try {
                for(int i=0;i<128;i++) {
                    var a=new Adapter { size=Marshal.SizeOf(typeof(Adapter)) };
                    if(!EnumDisplayDevices(null,i,ref a,0)) break;
                    seen=true;
                    string name=(a.name??"").ToLowerInvariant();
                    if(!Virtual(name)) continue;
                    installed=true;
                    if((a.flags&1)==0) continue;
                    if(name.Contains("gameviewer")) return UuActive;
                    active=true;
                }
            } catch { return "未知"; }
            return active?"已启用":installed?"已识别，未启用":seen?"未检测到活动虚拟屏":"未知";
        }
        static bool PhysicalAdapter(string device) {
            for(int i=0;i<128;i++) {
                var a=new Adapter { size=Marshal.SizeOf(typeof(Adapter)) };
                if(!EnumDisplayDevices(null,i,ref a,0)) break;
                if(a.device==device) return (a.flags&1)!=0 && !Virtual((a.name??"").ToLowerInvariant());
            }
            return false;
        }
        // Only read DDC/CI power code D6. An inactive path or timeout cannot prove the panel is off.
        public static string PhysicalStatus() {
            int lit=0,dark=0,unknown=0;
            try {
                bool ok=EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,delegate(IntPtr h,IntPtr dc,IntPtr r,IntPtr arg) {
                    try {
                        var info=new MonitorInfo { size=Marshal.SizeOf(typeof(MonitorInfo)) };
                        if(!GetMonitorInfo(h,ref info)) { unknown++; return true; }
                        if(!PhysicalAdapter(info.device)) return true;
                        uint count;
                        if(!GetNumberOfPhysicalMonitorsFromHMONITOR(h,out count) || count<1 || count>32) { unknown++; return true; }
                        var panels=new Panel[count];
                        if(!GetPhysicalMonitorsFromHMONITOR(h,count,panels)) { unknown++; return true; }
                        try {
                            foreach(var panel in panels) {
                                uint power,maximum;
                                if(!GetVCPFeatureAndVCPFeatureReply(panel.handle,0xD6,IntPtr.Zero,out power,out maximum)) unknown++;
                                else if(power==1) lit++;
                                else if(power>=2 && power<=4) dark++;
                                else unknown++;
                            }
                        } finally { DestroyPhysicalMonitors(count,panels); }
                    } catch { unknown++; }
                    return true;
                },IntPtr.Zero);
                if(!ok) return "未知";
            } catch { return "未知"; }
            if(lit>0 && dark>0) return "部分亮屏";
            if(lit>0) return unknown>0?"有屏幕亮起":"亮屏";
            if(dark>0 && unknown==0) return "待机或关闭";
            return "未知（未取得电源状态）";
        }
    }
}
