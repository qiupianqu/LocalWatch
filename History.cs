using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace LocalWatch {
    public sealed class History {
        public const int DefaultInterval=90;
        public const int MaxInterval=1440;
        public int checkIntervalMinutes=DefaultInterval;
        public const string Ask="ask", Tray="tray", Exit="exit";
        public string closeAction=Ask;
        public string lastLogoutLocal = "";
        public DateTime lastAttemptUtc;
        public DateTime lastSuccessUtc;
        public DateTime lastCheckUtc;
        public DateTime lastScanUtc;
        public string lastResult = "尚无本地检查记录";
        public string lastFault = "";
        public int faultCount;
        public string lastNotifiedFault = "";
        public string lastLocalOutcome = "";
        public DateTime lastLocalCheckUtc;

        static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
        static readonly string FileName = Path.Combine(Root, "local-state.json");
        public static readonly string Log = Path.Combine(Root, "local-events.log");
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        static readonly Regex Event = new Regex(
            @"""type""\s*:\s*""noOperation""\s*,\s*""localtime""\s*:\s*""(?<when>\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)""",
            RegexOptions.CultureInvariant);
        const string Stamp = "yyyy-MM-dd HH:mm:ss";

        public static bool SchedulerMayRun() {
            string folder=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(String.IsNullOrWhiteSpace(folder))
                folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
            string path=Path.Combine(folder,"automations","vs-code","automation.toml");
            try {
                foreach(string line in File.ReadLines(path)) {
                    if(Regex.IsMatch(line,@"^\s*status\s*=\s*""PAUSED""\s*$")) return false;
                }
                return true;
            } catch(FileNotFoundException) { return false; }
              catch(DirectoryNotFoundException) { return false; }
              catch(IOException) { return true; }
              catch(UnauthorizedAccessException) { return true; }
        }

        public string PriorOutcome(string eventTime) {
            if(lastLocalCheckUtc==default(DateTime) ||
                String.CompareOrdinal(lastLocalCheckUtc.ToLocalTime().ToString(Stamp),eventTime)>0)
                return "此前本机点击情况未知";
            return "此前本机检查 "+lastLocalCheckUtc.ToLocalTime().ToString("MM-dd HH:mm")+" "+lastLocalOutcome;
        }

        public static History Load() {
            var h = File.Exists(FileName) ? Json.Deserialize<History>(File.ReadAllText(FileName)) : new History();
            if (h == null) throw new InvalidDataException();
            if (h.checkIntervalMinutes<1 || h.checkIntervalMinutes>MaxInterval)
                h.checkIntervalMinutes=DefaultInterval;
            if(h.closeAction!=Tray && h.closeAction!=Exit) h.closeAction=Ask;

            return h;
        }


        readonly object writer=new object();
        public void SetCloseAction(string action) {
            if(action!=Ask && action!=Tray && action!=Exit) throw new ArgumentOutOfRangeException("action");
            lock(writer) {
                string old=closeAction;
                closeAction=action;
                try { SaveCore(); }
                catch { closeAction=old; throw; }
            }
        }
        public void SetInterval(int minutes) {
            if(minutes<1 || minutes>MaxInterval) throw new ArgumentOutOfRangeException("minutes");
            lock(writer) {
                int old=checkIntervalMinutes;
                checkIntervalMinutes=minutes;
                try { SaveCore(); }
                catch { checkIntervalMinutes=old; throw; }
            }
        }
        public void Save() { lock(writer) SaveCore(); }
        void SaveCore() {
            var tmp = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllText(tmp, Json.Serialize(this), new UTF8Encoding(false));
                if (File.Exists(FileName)) File.Replace(tmp, FileName, null);
                else File.Move(tmp, FileName);
            } finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        public static void Write(string message) {
            File.AppendAllText(Log, DateTimeOffset.Now.ToString("o") + " " + message + Environment.NewLine, new UTF8Encoding(false));
        }

        public sealed class Scan {
            public readonly SortedSet<string> Found = new SortedSet<string>(StringComparer.Ordinal);
            public string Issue = "";
            public DateTime Started = DateTime.UtcNow;
        }

        public static Scan ReadEvents(DateTime priorScan, string baseline) {
            var scan = new Scan();
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                      @"Sangfor\aTrust\logs");
            var today = DateTime.Today;
            var start = priorScan == default(DateTime) ? today : priorScan.ToLocalTime().Date;
            if (start < today.AddDays(-7)) start = today.AddDays(-7);
            if (start > today) start = today;
            for (var day = start; day <= today; day = day.AddDays(1)) {
                var path = Path.Combine(folder, "aTrustTray." + day.ToString("yyyyMMdd") + ".log");
                try {
                    using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(file, Encoding.UTF8, true)) {
                        string line;
                        while ((line = reader.ReadLine()) != null) {
                            if (!line.Contains("noOperation")) continue;
                            foreach (Match m in Event.Matches(line)) {
                                string stamp = m.Groups["when"].Value;
                                DateTime valid;
                                if (String.CompareOrdinal(stamp, baseline) > 0 &&
                                    DateTime.TryParseExact(stamp, Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out valid))
                                    scan.Found.Add(stamp);
                            }
                        }
                    }
                } catch (FileNotFoundException) {
                    if (day == today) scan.Issue = "尚未找到今天的 aTrustTray 日志";
                } catch (IOException) { scan.Issue = "暂时无法读取 aTrustTray 日志"; }
                  catch (UnauthorizedAccessException) { scan.Issue = "没有读取 aTrustTray 日志的权限"; }
            }
            return scan;
        }
    }
}
