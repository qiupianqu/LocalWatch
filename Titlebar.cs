using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

namespace LocalWatch {
    internal static partial class Session {
        delegate bool EnumProc(IntPtr hwnd, IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr arg);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder s,int length);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,int relation);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h,uint msg,IntPtr wp,IntPtr lp,uint flags,uint ms,out IntPtr result);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,int attr,out Bounds rect,int bytes);
        [StructLayout(LayoutKind.Sequential)] struct Bounds { public int left,top,right,bottom; }
        [StructLayout(LayoutKind.Sequential)] struct Mouse { public int x,y,data,flags,time; public IntPtr info; }
        [StructLayout(LayoutKind.Sequential)] struct Input { public uint type; public Mouse mouse; }
        [DllImport("user32.dll")] static extern uint SendInput(uint count,Input[] inputs,int size);
        const string Host="[SSH: nwafu]";
        static readonly Regex Sensitive=new Regex(@"(?i)password|passphrase|credential|reconnect|sign in|authentication|token|secret|\.env\b|\.pem\b|\.pfx\b|id_rsa|id_ed25519|密码|重连|重新连接|凭据|认证|登录|正在连接|正在打开远程");
        static string Caption(IntPtr h) {
            var s=new StringBuilder(1024);
            return GetWindowText(h,s,1024)>0?s.ToString():"";
        }
        // A disconnected title may contain an extra prefix. The click path
        // always keeps its original, stricter unique-window requirement.
        internal static bool HasNwafuWindow() { return Find(true)!=IntPtr.Zero; }
        static IntPtr Find(bool monitorOnly=false) {
            int count=0;
            IntPtr selected=IntPtr.Zero;
            bool ok=EnumWindows(delegate(IntPtr h,IntPtr arg) {
                if (!IsWindowVisible(h)) return true;
                string title=Caption(h);
                if (!title.Contains(Host) && !(monitorOnly && title.Contains("SSH: nwafu]"))) return true;
                int pid;
                GetWindowThreadProcessId(h,out pid);
                try {
                    using (var proc=Process.GetProcessById(pid)) {
                        if (!String.Equals(proc.ProcessName,"Code",StringComparison.OrdinalIgnoreCase)) return true;
                        if (proc.MainModule.FileVersionInfo.ProductName!="Visual Studio Code") return false;
                    }
                } catch { return false; }
                selected=h; count++;
                return true;
            }, IntPtr.Zero);
            return ok && (monitorOnly || count==1) ? selected : IntPtr.Zero;
        }
        static bool Allowed(IntPtr h,string title) {
            return h!=IntPtr.Zero && IsWindowVisible(h) && !IsIconic(h) && IsWindowEnabled(h)
                && Caption(h)==title && title.Contains(Host) && !Sensitive.IsMatch(title);
        }
        static bool OrdinaryUI(IntPtr h) {
            var root=AutomationElement.FromHandle(h);
            var blocked=new OrCondition(new PropertyCondition(AutomationElement.IsPasswordProperty,true),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Window),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Menu));
            if (root.FindFirst(TreeScope.Descendants,blocked)!=null) return false;
            var menu=root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.MenuBar));
            if (menu==null || menu.Current.IsOffscreen) return false;
            var focus=AutomationElement.FocusedElement;
            if (focus==null || focus.Current.IsPassword || Sensitive.IsMatch(focus.Current.Name??"")) return false;
            var boxes=root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit));
            foreach(AutomationElement box in boxes)
                if (!box.Current.IsOffscreen && Sensitive.IsMatch(box.Current.Name??"")) return false;
            return true;
        }
        static Rectangle Strip(IntPtr h) {
            Bounds r;
            if(DwmGetWindowAttribute(h,9,out r,16)!=0) return Rectangle.Empty;
            int dpi=(int)GetDpiForWindow(h);
            if(dpi<72 || dpi>480) return Rectangle.Empty;
            var b=new Rectangle(r.left,r.top,r.right-r.left,34*dpi/96);
            if(b.Width<500*dpi/96 || !Screen.FromHandle(h).Bounds.Contains(b)) return Rectangle.Empty;
            return b;
        }
        static bool CaptionAt(IntPtr h,int x,int y) {
            if(x<short.MinValue || x>short.MaxValue || y<short.MinValue || y>short.MaxValue) return false;
            Point p=new Point(x,y);
            if(GetAncestor(WindowFromPoint(p),2)!=h) return false;
            IntPtr hit;
            return SendMessageTimeout(h,0x84,IntPtr.Zero,new IntPtr((x&65535)|(y<<16)),2,120,out hit)!=IntPtr.Zero
                && hit.ToInt64()==2; // HTCAPTION
        }
        static bool IsBlank(IntPtr h,Point p,int padding) {
            foreach(int dx in new[]{0,-padding,padding})
                foreach(int dy in new[]{0,-padding/4,padding/4})
                    if(!CaptionAt(h,p.X+dx,p.Y+dy)) return false;
            return true;
        }
        // Keep only a transient capture of the title strip. All coordinates are physical pixels.
        static Point? Locate(IntPtr h,Rectangle b) {
            if (b.IsEmpty || GetForegroundWindow()!=h) return null;
            int y=b.Height/2, pad=Math.Max(16,b.Height*2/3);
            using(var bmp=new Bitmap(b.Width,b.Height,PixelFormat.Format32bppRgb)) {
                using(var g=Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location,Point.Empty,b.Size);
                int first=-1, best=-1, length=0;
                bool varied=false;
                int sample=bmp.GetPixel(0,y).ToArgb();
                for(int x=0;x<b.Width;x++) {
                    int color=bmp.GetPixel(x,y).ToArgb();
                    if(color!=sample) varied=true;
                    bool plain=x>pad*2 && x<b.Width-pad*7;
                    for(int j=y/2;plain && j<b.Height-y/2;j++)
                        plain=bmp.GetPixel(x,j).ToArgb()==color;
                    if(!plain || (first>=0 && color!=bmp.GetPixel(first,y).ToArgb())) first=-1;
                    if(!plain) continue;
                    if(first<0) first=x;
                    int width=x-first+1;
                    if(width<pad*2+1 || width<=length || (width-pad*2-1)%10!=0) continue;
                    int cx=b.Left+first+width/2;
                    if(CaptionAt(h,cx,b.Top+y)) { best=cx; length=width; }
                }
                if(!varied || best<0) return null;
                Point point=new Point(best,b.Top+y);
                return IsBlank(h,point,pad)?(Point?)point:null;
            }
        }
        static bool NoButtonsDown() {
            foreach(int key in new[]{1,2,4,16,17,18,27,91,92})
                if(GetAsyncKeyState(key)<0) return false;
            return !SystemInformation.MouseButtonsSwapped;
        }
        static bool Stable(IntPtr h,string title,Rectangle b,Point target) {
            Point actual;
            return GetForegroundWindow()==h && Allowed(h,title) && Strip(h)==b
                && GetCursorPos(out actual) && Math.Abs(actual.X-target.X)<=2 && Math.Abs(actual.Y-target.Y)<=2
                && CaptionAt(h,actual.X,actual.Y);
        }
        static int Axis(int relative,int length) {
            return (int)(((long)relative*65536+32768)/length);
        }
        static string TryTitlebar(CancellationToken token,int epoch,History history,RemoteState.Guard guard) {
            bool attempted=false;
            try {
                if(token.IsCancellationRequested || !Ready(epoch,guard)) return "跳过 · 键鼠、UU 或桌面状态变化";
                IntPtr h=Find();
                if(h==IntPtr.Zero) return "跳过 · 未找到唯一目标窗口";
                string title=Caption(h);
                if(!Allowed(h,title)) return "跳过 · 窗口不可用或标题敏感";
                if(token.IsCancellationRequested || !NoButtonsDown() || !Ready(epoch,guard)) return "跳过 · 检测到操作或状态变化";
                if(GetForegroundWindow()!=h && !SetForegroundWindow(h)) return "跳过 · 系统未允许切换前台窗口";
                Thread.Sleep(350);
                if(!Ready(epoch,guard) || GetForegroundWindow()!=h || !Allowed(h,title) || !OrdinaryUI(h))
                    return "跳过 · 窗口、认证或桌面状态不符";
                var b=Strip(h);
                var initial=Locate(h,b);
                if(!initial.HasValue) return "跳过 · 无法定位空白标题栏";
                string motion;
                string second=Sample(token,epoch,guard,out motion);
                if(second!=null) return second;
                if(!guard.Refresh(token) || !Ready(epoch,guard)) return "跳过 · UU 连接或键鼠状态发生变化";
                Point before,after;
                if(!GetCursorPos(out before) || Find()!=h || !Allowed(h,title) || !OrdinaryUI(h) ||
                   b!=Strip(h) || GetForegroundWindow()!=h) return "跳过 · 复查时窗口状态变化";
                var latest=Locate(h,b);
                if(!latest.HasValue || latest!=initial) return "跳过 · 无法定位稳定的空白标题栏";
                Point pt=latest.Value;
                var area=SystemInformation.VirtualScreen;
                if(!area.Contains(pt) || area.Width>65535 || area.Height>65535) return "跳过 · 显示布局不支持";
                var batch=new Input[3];
                batch[0].mouse.flags=0xC001; // MOVE | ABSOLUTE | VIRTUALDESK
                batch[0].mouse.x=Axis(pt.X-area.Left,area.Width);
                batch[0].mouse.y=Axis(pt.Y-area.Top,area.Height);
                batch[1].mouse.flags=2; batch[2].mouse.flags=4;
                if(History.SchedulerMayRun()) return "跳过 · 原定时任务可能运行";
                if(token.IsCancellationRequested || !Ready(epoch,guard)) return "跳过 · 已停止或桌面变化";
                if(!Allowed(h,title) || GetForegroundWindow()!=h || Strip(h)!=b || !CaptionAt(h,pt.X,pt.Y)
                    || !GetCursorPos(out after) || before!=after || !NoButtonsDown() || !Ready(epoch,guard)
                    || token.IsCancellationRequested) return "跳过 · 最终检查时状态变化";
                history.lastAttemptUtc=DateTime.UtcNow;
                attempted=true;
                uint written=SendInput(3,batch,Marshal.SizeOf(typeof(Input)));
                if(written!=3) return "故障 · 输入结果不明，未重试";
                bool immediate=Stable(h,title,b,pt);
                Thread.Sleep(3000);
                if(!DefaultDesktop() || !Stable(h,title,b,pt) || Locate(h,b)!=pt)
                    return "故障 · 延迟复查未确认落点，未重试";
                history.lastSuccessUtc=history.lastAttemptUtc;
                return immediate?"成功 · 标题栏单击并复查通过":"成功 · 延迟复查确认标题栏位置";
            } catch(OperationCanceledException) { throw; }
              catch(Exception ex) { return "故障 · "+(attempted?"点击结果不明，未重试":"窗口检查失败")+" "+ex.GetType().Name; }
        }
    }
}
