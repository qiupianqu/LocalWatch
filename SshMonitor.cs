using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalWatch {
    // Observe the existing Remote-SSH session only. No socket, remote command,
    // window reload or competing port forward is needed for monitoring.
    internal enum SshPhase { Absent, Unknown, Connecting, Connected, Lost, Retrying, Prompt, Failed, Timeout, Multiple }

    internal sealed class SshStatus {
        public SshPhase Phase;
        public string Method="";
        public int Pid;
        public TimeSpan Spawn;
        public SshStatus(SshPhase phase) { Phase=phase; }
        public string Label {
            get {
                switch(Phase) {
                    case SshPhase.Absent: return "未打开";
                    case SshPhase.Connecting: return "正在连接";
                    case SshPhase.Connected: return "已连接"+(Method==""?"":" · "+Method);
                    case SshPhase.Lost: return "连接已中断";
                    case SshPhase.Retrying: return "正在重连";
                    case SshPhase.Prompt: return "等待身份验证";
                    case SshPhase.Failed: return "连接失败";
                    case SshPhase.Timeout: return "身份验证超时";
                    case SshPhase.Multiple: return "多个会话";
                    default: return "无法确认";
                }
            }
        }
        public string Detail {
            get {
                switch(Phase) {
                    case SshPhase.Absent: return "打开 VS Code 的 nwafu 远程窗口后将自动监测。";
                    case SshPhase.Connected: return "已核对 Remote-SSH 连接记录和本机 SSH 进程。";
                    case SshPhase.Lost: return "原连接已关闭，等待 Remote-SSH 重连。";
                    case SshPhase.Retrying: return "Remote-SSH 正在尝试恢复原窗口的连接。";
                    case SshPhase.Prompt: return "请在 VS Code 中完成验证。连接守望不会代填密码。";
                    case SshPhase.Timeout: return "等待验证已超时，请查看 VS Code 的登录提示。";
                    case SshPhase.Failed: return "本次连接未成功，请查看 VS Code 的 Remote-SSH 输出。";
                    case SshPhase.Multiple: return "检测到多个 nwafu 会话，暂不合并判断或提醒。";
                    case SshPhase.Connecting: return "等待 Remote-SSH 完成登录和建立连接。";
                    default: return "暂时无法核实连接，请查看 VS Code 的 Remote-SSH 输出。";
                }
            }
        }
    }
    internal sealed class SshMonitor {
        static readonly Regex Resolver=new Regex(@"SSH Resolver called for ""([^""]+)""");
        static readonly Regex Spawned=new Regex(@"^\[(\d\d:\d\d:\d\d)\.\d+\].*Spawned ssh, pid=(\d+)");
        static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"Code\logs");
        const string Target="ssh-remote+nwafu";

        internal static SshStatus Parse(TextReader input) {
            SshStatus state=null;
            string line;
            while((line=input.ReadLine())!=null) {
                if(!line.StartsWith("[") || line.Contains("] [server] ")) continue;
                var host=Resolver.Match(line);
                if(host.Success) {
                    state=host.Groups[1].Value!=Target ? null :
                        new SshStatus(line.Contains("(Reconnection)")?SshPhase.Retrying:SshPhase.Connecting);
                    continue;
                }
                if(state==null) continue;
                var spawn=Spawned.Match(line);
                if(spawn.Success) {
                    Int32.TryParse(spawn.Groups[2].Value,out state.Pid);
                    TimeSpan.TryParse(spawn.Groups[1].Value,CultureInfo.InvariantCulture,out state.Spawn);
                }
                if(line.Contains("Askpass request timed out")) state.Phase=SshPhase.Timeout;
                else if(state.Phase==SshPhase.Timeout) continue;
                else if(line.Contains("Resolver error:") || line.Contains("Handling auth request failed") ||
                        line.Contains("Failed to get SSH credentials")) state.Phase=SshPhase.Failed;
                else if(line.Contains("Got askpass request:")) state.Phase=SshPhase.Prompt;
                else if(line.Contains("Authenticated to ")) {
                    state.Method=line.Contains("\"publickey\"")?"公钥":line.Contains("\"password\"")?"密码":"";
                    if(state.Phase==SshPhase.Prompt) state.Phase=SshPhase.Connecting;
                } else if(line.Contains("Resolved \""+Target+"\" to ") ||
                    line.Contains("Exec server for "+Target+" created and cached")) state.Phase=SshPhase.Connected;
                else if(line.Contains("Exec server for "+Target+" closed") || line.Contains("ssh child died")) {
                    if(state.Phase!=SshPhase.Failed) state.Phase=SshPhase.Lost;
                }
            }
            return state;
        }

        // Compare PID and spawn time so a stale log or another ssh.exe cannot
        // turn a disconnected session green. Time of day wraps at midnight.
        static bool Alive(SshStatus state,int session,DateTime codeStart) {
            try {
                using(var p=Process.GetProcessById(state.Pid)) {
                    if(p.SessionId!=session || p.ProcessName!="ssh" || p.StartTime<codeStart) return false;
                    double delta=Math.Abs((p.StartTime.TimeOfDay-state.Spawn).TotalSeconds);
                    return Math.Min(delta,86400-delta)<10 && !p.HasExited;
                }
            } catch(ArgumentException) { return false; }
        }
        internal static SshStatus Read() {
            int session;
            using(var current=Process.GetCurrentProcess()) session=current.SessionId;
            DateTime codeStart=DateTime.MaxValue;
            foreach(var p in Process.GetProcessesByName("Code")) using(p) {
                try { if(p.SessionId==session && p.StartTime<codeStart) codeStart=p.StartTime; }
                catch(InvalidOperationException) {}
            }
            if(codeStart==DateTime.MaxValue) return new SshStatus(SshPhase.Absent);
            var candidates=new List<SshStatus>();
            foreach(var folder in Directory.GetDirectories(Root)) {
                DateTime start;
                if(!DateTime.TryParseExact(Path.GetFileName(folder),"yyyyMMdd'T'HHmmss",CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out start) || Math.Abs((start-codeStart).TotalSeconds)>60) continue;
                foreach(var window in Directory.GetDirectories(folder,"window*")) {
                    string parent=Path.Combine(window,"exthost");
                    if(!Directory.Exists(parent)) continue;
                    var output=Directory.GetDirectories(parent,"output_logging_*").OrderByDescending(x=>x).FirstOrDefault();
                    if(output==null) continue;
                    foreach(string file in Directory.GetFiles(output,"*-Remote - SSH.log")) {
                        SshStatus state;
                        using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                        using(var reader=new StreamReader(stream,Encoding.UTF8,true)) state=Parse(reader);
                        if(state==null) continue;
                        if(state.Phase==SshPhase.Connected || state.Phase==SshPhase.Prompt) {
                            if(state.Pid==0) state.Phase=SshPhase.Unknown;
                            else if(!Alive(state,session,codeStart)) state.Phase=SshPhase.Lost;
                        }
                        candidates.Add(state);
                    }
                }
            }
            var live=candidates.Where(x=>x.Phase==SshPhase.Connected || x.Phase==SshPhase.Prompt).ToList();
            if(live.Count==1) return live[0];
            if(live.Count>1) return new SshStatus(SshPhase.Multiple);
            if(!Session.HasNwafuWindow()) return new SshStatus(SshPhase.Absent);
            return candidates.Count==1?candidates[0]:new SshStatus(candidates.Count==0?SshPhase.Unknown:SshPhase.Multiple);
        }

        SshPhase previous=SshPhase.Absent;
        DateTime since,interrupted;
        bool notified;
        internal bool ShouldWarn(SshPhase phase,DateTime now) {
            if(phase!=previous) { previous=phase; since=now; }
            if(phase==SshPhase.Absent || phase==SshPhase.Connected) {
                notified=false; interrupted=DateTime.MinValue;
            }
            if((phase==SshPhase.Lost || phase==SshPhase.Retrying || phase==SshPhase.Failed)
                && interrupted==DateTime.MinValue) interrupted=now;
            if(notified) return false;
            double seconds=(now-since).TotalSeconds;
            if(phase==SshPhase.Timeout || (phase==SshPhase.Failed && seconds>=10) ||
                (phase==SshPhase.Prompt && seconds>=30) ||
                ((phase==SshPhase.Lost || phase==SshPhase.Retrying) && (now-interrupted).TotalSeconds>=60)) {
                notified=true;
                return true;
            }
            return false;
        }
    }
}
