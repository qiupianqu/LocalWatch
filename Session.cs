using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Threading;

namespace LocalWatch {
    internal static partial class Session {
        [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr hwnd, ref Guid id, int flags);
        [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(IntPtr handle);
        [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(int flags, bool inherit, int access);
        [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool GetUserObjectInformation(IntPtr obj,int index,System.Text.StringBuilder buffer,int bytes,out int needed);
        [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);

        static Guid displayId = new Guid("2b84c20e-ad23-4ddf-93db-05ffbd7efca5");
        static IntPtr subscription;
        static volatile int display = -1;
        static int generation;
        public static int Epoch { get { return Volatile.Read(ref generation); } }
        public static void Subscribe(IntPtr hwnd) {
            Unsubscribe();
            subscription = RegisterPowerSettingNotification(hwnd, ref displayId, 0);
        }
        public static void Unsubscribe() {
            display = -1;
            Interlocked.Increment(ref generation);
            if (subscription != IntPtr.Zero) UnregisterPowerSettingNotification(subscription);
            subscription = IntPtr.Zero;
        }
        public static void Power(IntPtr data) {
            if (data == IntPtr.Zero || (Guid)Marshal.PtrToStructure(data,typeof(Guid)) != displayId ||
                Marshal.ReadInt32(data,16)!=4) return;
            display = Marshal.ReadInt32(data,20);
            Interlocked.Increment(ref generation);
        }
        public static string Display {
            get { switch(display) {
                case 0:return "息屏"; case 1:return "亮屏"; case 2:return "变暗"; default:return "未知";
            } }
        }
        static bool DefaultDesktop() {
            using(var process = Process.GetCurrentProcess()) {
                if (process.SessionId==0 || process.SessionId!=WTSGetActiveConsoleSessionId()) return false;
            }
            var desktop = OpenInputDesktop(0,false,1);
            if (desktop==IntPtr.Zero) return false;
            try {
                var name = new System.Text.StringBuilder(256);
                int needed;
                return GetUserObjectInformation(desktop,2,name,512,out needed) &&
                    String.Equals(name.ToString(),"Default",StringComparison.OrdinalIgnoreCase);
            } finally { CloseDesktop(desktop); }
        }
        static string Block(int epoch,RemoteState.Guard guard) {
            if(!DefaultDesktop() || Epoch!=epoch) return "跳过 · 桌面或显示状态变化";
            if(display<0 || display>2) return "故障 · 显示器状态未知";
            return guard.Block(display==0,display==1);
        }
        static bool Ready(int epoch,RemoteState.Guard guard) {
            return guard.SameSession() && Block(epoch,guard)==null;
        }
        public static string Inspect(CancellationToken cancel,bool allowClick,History history,out string motion) {
            motion="未知";
            int epoch=Epoch;
            uint stamp,idle;
            if(!DefaultDesktop()) return "跳过 · 锁屏或本机会话不可用";
            if(!RemoteState.Input(out stamp,out idle)) return "跳过 · 键鼠空闲时间未知";
            var guard=new RemoteState.Guard(RemoteState.Read(cancel),stamp);
            string outcome=Sample(cancel,epoch,guard,out motion);
            if(!allowClick || outcome!=null) return outcome;
            cancel.ThrowIfCancellationRequested();
            return TryTitlebar(cancel,epoch,history,guard);
        }
        static string Sample(CancellationToken cancel, int epoch, RemoteState.Guard guard,out string motion) {
            motion="未知";
            if (!DefaultDesktop()) return "跳过 · 锁屏或本机会话不可用";
            Point previous;
            if (!GetCursorPos(out previous)) return "故障 · 无法读取光标";
            bool moving=false;
            for(int i=0;i<12;i++) {
                if (cancel.WaitHandle.WaitOne(250)) cancel.ThrowIfCancellationRequested();
                Point p;
                if (!GetCursorPos(out p)) return "故障 · 无法读取光标";
                if (p!=previous) moving=true;
                previous=p;
            }
            motion=moving?"移动":"静止";
            if (moving) return "跳过 · 光标移动";
            return Block(epoch,guard);
        }
    }
}
