using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;

namespace LocalWatch {
    internal enum RemoteKind { Unknown, Absent, Streaming }
    internal sealed class RemoteState {
        public const int IdleMinutes=15;
        public readonly RemoteKind Kind;
        public readonly int Pid;
        public readonly string Virtual;
        public readonly uint Checked;
        public string Summary {
            get {
                if(Kind==RemoteKind.Streaming) return "被控串流中（推断）";
                if(Kind==RemoteKind.Absent) return "未检测到被控进程";
                return "无法确认连接";
            }
        }
        public bool Fresh { get { return unchecked(Tick()-Checked)<30000; } }
        RemoteState(RemoteKind kind,int pid,string screens) {
            Kind=kind; Pid=pid; Virtual=screens; Checked=Tick();
        }
        [StructLayout(LayoutKind.Sequential)]
        struct LastInput { public uint size, tick; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput input);
        [DllImport("kernel32.dll",EntryPoint="GetTickCount")] static extern uint Tick();
        // Query the session's last input timestamp only. Never capture or persist keystrokes.
        public static bool Input(out uint stamp,out uint elapsed) {
            var info=new LastInput { size=(uint)Marshal.SizeOf(typeof(LastInput)) };
            stamp=elapsed=0;
            if(!GetLastInputInfo(ref info)) return false;
            stamp=info.tick;
            elapsed=unchecked(Tick()-stamp);
            return elapsed<0x80000000;
        }
        public static string IdleText() {
            uint stamp,elapsed;
            if(!Input(out stamp,out elapsed)) return "未知";
            var t=TimeSpan.FromMilliseconds(elapsed);
            return (t.TotalHours>=1?(int)t.TotalHours+" 小时 ":"")+t.Minutes+" 分 "+t.Seconds+" 秒";
        }
        static int Server() {
            try {
                int session;
                using(var p=Process.GetCurrentProcess()) session=p.SessionId;
                int id=0;
                var processes=Process.GetProcessesByName("GameViewerServer");
                try {
                    foreach(var p in processes) {
                        if(p.SessionId!=session) continue;
                        if(id!=0) return -1;
                        id=p.Id;
                    }
                } finally { foreach(var p in processes) p.Dispose(); }
                return id;
            } catch { return -1; }
        }
        static Dictionary<string,ulong> Running(int pid) {
            var sample=new Dictionary<string,ulong>();
            string prefix="pid_"+pid+"_";
            var query="SELECT Name,RunningTime FROM Win32_PerfRawData_GPUPerformanceCounters_GPUEngine WHERE Name LIKE '"+prefix+"%'";
            using(var reader=new ManagementObjectSearcher(query)) {
                reader.Options.Timeout=TimeSpan.FromSeconds(3);
                using(var results=reader.Get()) {
                    foreach(ManagementObject item in results) using(item) {
                        string key=Convert.ToString(item["Name"]);
                        if(key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                            sample[key]=Convert.ToUInt64(item["RunningTime"]);
                    }
                }
            }
            return sample;
        }
        public static RemoteState Read(CancellationToken token) {
            string virtualDisplay=Displays.VirtualStatus();
            int pid=Server();
            if(pid==0) return new RemoteState(RemoteKind.Absent,0,virtualDisplay);
            if(pid>0) try {
                var first=Running(pid);
                if(token.WaitHandle.WaitOne(1100)) token.ThrowIfCancellationRequested();
                bool codec=false,copy=false;
                foreach(var kv in Running(pid)) {
                    ulong prior;
                    if(!first.TryGetValue(kv.Key,out prior) || kv.Value<=prior) continue;
                    string name=kv.Key.ToLowerInvariant().Replace(" ","").Replace("_","");
                    if(name.Contains("engtypevideocodec") || name.Contains("engtypevideoencode")) codec=true;
                    if(name.Contains("engtypecopy") || name.Contains("engtype3d")) copy=true;
                }
                if(codec && (copy || virtualDisplay==Displays.UuActive) && pid==Server())
                    return new RemoteState(RemoteKind.Streaming,pid,virtualDisplay);
            } catch(OperationCanceledException) { throw; }
              catch { /* Driver unavailable, no proof of streaming. */ }
            return new RemoteState(RemoteKind.Unknown,pid,virtualDisplay);
        }
        // Bind one decision to a single input timestamp for the full check.
        internal sealed class Guard {
            RemoteState snapshot;
            readonly uint stamp;
            public Guard(RemoteState current,uint start) { snapshot=current; stamp=start; }
            public string Block(bool off,bool on) {
                uint latest,elapsed;
                if(!Input(out latest,out elapsed)) return "跳过 · 键鼠空闲时间未知";
                if(latest!=stamp) return "跳过 · 检查期间有键鼠输入";
                if(!snapshot.Fresh) return "跳过 · UU 状态已过期";
                if(snapshot.Kind!=RemoteKind.Absent && elapsed<IdleMinutes*60000U)
                    return "跳过 · UU 防打扰，键鼠空闲不足 15 分钟";
                if(off) return null;
                if(on && snapshot.Kind==RemoteKind.Streaming) return null;
                return on && snapshot.Kind==RemoteKind.Unknown ?
                    "跳过 · 亮屏且无法确认 UU 被控状态":"跳过 · Windows 未息屏";
            }
            public bool SameSession() { return snapshot.Pid==Server(); }
            public bool Refresh(CancellationToken token) {
                var newer=Read(token);
                if(newer.Kind!=snapshot.Kind || newer.Pid!=snapshot.Pid || newer.Virtual!=snapshot.Virtual) return false;
                snapshot=newer;
                return true;
            }
        }
    }
}
