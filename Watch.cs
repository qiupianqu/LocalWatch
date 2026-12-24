using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Input;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Net.NetworkInformation;
using Forms = System.Windows.Forms;

namespace LocalWatch {
    internal sealed partial class TrayMenu : ContextMenu {
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        const int WM_ACTIVATE=0x0006, WM_ACTIVATEAPP=0x001C, WM_CANCELMODE=0x001F;
        HwndSource popup;

        public TrayMenu() {
            InitializeComponent();
            Opened+=delegate {
                // NotifyIcon belongs to WinForms. Bring only this popup to the
                // foreground so Windows delivers outside clicks to WPF's capture.
                popup=PresentationSource.FromVisual(this) as HwndSource;
                if(popup==null || popup.IsDisposed) return;
                popup.AddHook(OnPopupMessage);
                SetForegroundWindow(popup.Handle);
            };
            Closed+=delegate {
                if(popup!=null && !popup.IsDisposed) popup.RemoveHook(OnPopupMessage);
                popup=null;
            };
            PreviewMouseDown+=delegate(object sender,MouseButtonEventArgs e) {
                if(!(ContainerFromElement(this,e.OriginalSource as DependencyObject) is MenuItem))
                    IsOpen=false;
            };
            PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
                if(e.Key==Key.Escape) { IsOpen=false; e.Handled=true; }
            };
        }
        IntPtr OnPopupMessage(IntPtr hwnd,int msg,IntPtr wp,IntPtr lp,ref bool handled) {
            if(msg==WM_CANCELMODE || (msg==WM_ACTIVATEAPP && wp==IntPtr.Zero) ||
                    (msg==WM_ACTIVATE && (wp.ToInt64() & 0xffff)==0)) {
                // Avoid destroying a popup inside a native activation callback.
                var current=popup;
                Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(delegate {
                    if(IsOpen && popup==current) IsOpen=false;
                }));
            }
            return IntPtr.Zero;
        }
    }

    internal sealed partial class Watch : Window {
        readonly History history;
        readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        readonly TrayMenu trayMenu=new TrayMenu();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval=TimeSpan.FromSeconds(2) };
        HwndSource source;
        const string Hint="UU 被控期间，键鼠空闲满 15 分钟才允许亮屏点击。如有同类定时任务，请先暂停。";
        readonly CancellationTokenSource statusLifetime=new CancellationTokenSource();
        readonly SshMonitor sshMonitor=new SshMonitor();
        DateTime nextSsh;
        bool readingSsh;
        string lastSsh="";
        bool updatingRemote,updatingPanel;
        RemoteState lastRemote;
        DateTime nextRemote, nextPanel;
        DateTime nextScan=DateTime.MinValue, nextCheck;
        CancellationTokenSource running = new CancellationTokenSource();
        bool busy, enabled, closing;
        bool editingCloseAction;
        string issue="", network="";

        const string InstanceName=@"Local\NwafuLocalWatch-v1";
        const string TrayTip="连接守望 · 本机监测";
        const int ExitTimeoutMs=4000;

        // A second launch either restores the current window or takes ownership
        // once an instance that is already shutting down releases the mutex.
        static bool Acquire(Mutex single,EventWaitHandle show,EventWaitHandle shown) {
            try {
                if(single.WaitOne(0)) return true;
                shown.Reset();
                show.Set();
                int index=WaitHandle.WaitAny(new WaitHandle[] { single,shown },ExitTimeoutMs+2000);
                if(index==WaitHandle.WaitTimeout)
                    MessageBox.Show("已有实例未响应。请检查旧版连接守望是否仍在运行。","连接守望");
                return index==0;
            } catch(AbandonedMutexException) { return true; }
        }
        [STAThread]
        static void Main() {
            using(var single=new Mutex(false,InstanceName))
            using(var show=new EventWaitHandle(false,EventResetMode.AutoReset,InstanceName+"-show"))
            using(var shown=new EventWaitHandle(false,EventResetMode.ManualReset,InstanceName+"-shown")) {
                if(!Acquire(single,show,shown)) return;
                Watch window=null;
                try {
                    Forms.Application.EnableVisualStyles();
                    var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
                    window=new Watch();
                    var listener=ThreadPool.RegisterWaitForSingleObject(show,delegate {
                        window.Dispatcher.BeginInvoke(new Action(delegate {
                            if(window.closing) return;
                            window.RestoreWindow();
                            shown.Set();
                        }));
                    },null,Timeout.Infinite,false);
                    if(Array.IndexOf(Environment.GetCommandLineArgs(),"--tray")>=0) {
                        window.ShowActivated=false;
                        window.WindowState=WindowState.Minimized;
                        window.ShowInTaskbar=false;
                        window.Loaded+=delegate { window.Hide(); window.ShowInTaskbar=true; };
                    }
                    try { app.Run(window); }
                    finally { listener.Unregister(null); }
                } catch(Exception e) {
                    if(window==null || !window.closing)
                        MessageBox.Show("无法启动或保存状态，请检查本地目录的写入权限和状态文件。\n" + e.GetType().Name,
                            "连接守望",MessageBoxButton.OK,MessageBoxImage.Warning);
                } finally {
                    single.ReleaseMutex();
                }
            }
        }
        public Watch() {
            history=History.Load();
            history.Save();
            InitializeComponent();
            Width=Math.Min(Width,SystemParameters.WorkArea.Width-16);
            MaxHeight=Math.Max(MinHeight,SystemParameters.WorkArea.Height-16);
            SizeChanged+=delegate(object sender,SizeChangedEventArgs args) {
                LayoutActions();
                if(args.HeightChanged && IsLoaded && IsVisible && WindowState==WindowState.Normal
                    && args.NewSize.Height>args.PreviousSize.Height && source!=null && !source.IsDisposed) {
                    var area=Forms.Screen.FromHandle(source.Handle).WorkingArea;
                    double scale=source.CompositionTarget.TransformFromDevice.M22;
                    double bottom=(area.Bottom-8)*scale;
                    if(Top+ActualHeight>bottom) Top=Math.Max(area.Top*scale,bottom-ActualHeight);
                }
            };
            activityScroll.PreviewMouseWheel+=delegate(object sender,MouseWheelEventArgs e) {
                if(dashboard.ScrollableHeight<=0) return;
                if(e.Delta>0 && activityScroll.VerticalOffset<=0) dashboard.LineUp();
                else if(e.Delta<0 && activityScroll.VerticalOffset>=activityScroll.ScrollableHeight) dashboard.LineDown();
                else return;
                e.Handled=true;
            };
            activityDetails.Expanded+=delegate {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                    if(activityDetails.IsExpanded && activityDetails.IsVisible) activityDetails.BringIntoView();
                }));
            };
            actionRow.SizeChanged+=delegate { LayoutActions(); };
            actions.SizeChanged+=delegate { LayoutActions(); };
            editPeriod.Click+=delegate { EditInterval(intervalPanel.Visibility!=Visibility.Visible); };
            cancelPeriod.Click+=delegate { EditInterval(false); };
            savePeriod.Click+=delegate { SaveInterval(); };
            minutes.TextChanged+=delegate { intervalError.Visibility=Visibility.Collapsed; };
            intervalPanel.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
                if(e.Key==Key.Escape) { EditInterval(false); e.Handled=true; }
                else if(e.Key==Key.Enter && minutes.IsKeyboardFocused) { SaveInterval(); e.Handled=true; }
            };
            check.Click+=delegate { nextPanel=nextRemote=nextSsh=DateTime.MinValue; UpdateStatus(); ReadSsh(); Run(false,true); };
            sshSetup.Click+=delegate {
                try {
                    string path=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"NwafuSetup.exe");
                    using(System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute=false })) {}
                } catch { SetTip("无法打开公钥向导，请确认 NwafuSetup.exe 与连接守望在同一目录。",true); }
            };
            toggle.Click+=delegate { Toggle(); };
            Application.Current.SessionEnding+=delegate { ExitProgram(); };
            closeSettings.Click+=delegate { ShowCloseOptions(true); };
            chooseAsk.Click+=delegate { ChooseCloseAction(History.Ask); };
            chooseTray.Click+=delegate { ChooseCloseAction(History.Tray); };
            chooseExit.Click+=delegate { ChooseCloseAction(History.Exit); };
            cancelClose.Click+=delegate { DismissCloseOptions(); };
            PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
                if(e.Key==Key.Escape && closeOverlay.IsVisible) { DismissCloseOptions(); e.Handled=true; }
            };
            UpdateCloseLabel();
            net.Text="正在检查";
            logs.Text="正在读取";
            feedback.Text=Hint;
            tray.Icon=System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath);
            tray.Text=TrayTip;
            trayMenu.Closed+=delegate { if(!closing) tray.Text=TrayTip; };
            tray.DoubleClick+=delegate { RestoreWindow(); };
            trayMenu.open.Click+=delegate { RestoreWindow(); };
            trayMenu.settings.Click+=delegate { RestoreWindow(); EditInterval(true); };
            trayMenu.exit.Click+=delegate { trayMenu.IsOpen=false; ExitProgram(); };
            tray.MouseUp+=delegate(object sender,Forms.MouseEventArgs e) {
                if(e.Button==Forms.MouseButtons.Right && !closing) {
                    if(trayMenu.IsOpen) { trayMenu.IsOpen=false; return; }
                    trayMenu.Tag=(enabled?"已启用":"只读")+" · 下次 "+nextCheck.ToLocalTime().ToString("HH:mm");
                    int n=history.checkIntervalMinutes;
                    trayMenu.interval.Text=n+(n>=1000?" 分":" 分钟");
                    tray.Text="";
                    trayMenu.IsOpen=true;
                }
            };
            tray.Visible=true;
            StateChanged+=delegate {
                if(WindowState==WindowState.Minimized) { DismissCloseOptions(); Hide(); }
            };
            IsVisibleChanged+=delegate {
                if(IsVisible && !closing) { nextPanel=nextRemote=DateTime.MinValue; UpdateStatus(); }
            };
            nextCheck=DateTime.UtcNow;
            Loaded+=delegate {
                LayoutActions();
                Note("只读监测已启动，每分钟读取注销日志。");
                Tick();
                timer.Start();
            };
            timer.Tick+=delegate { Tick(); };
            UpdateLabels();
        }
        void LayoutActions() {
            double free=actionRow.ActualWidth-actions.ActualWidth;
            clockBlock.Width=free>310?Math.Floor(free-2):Double.NaN;
        }
        protected override void OnSourceInitialized(EventArgs e) {
            base.OnSourceInitialized(e);
            source=(HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(PowerMessage);
            Session.Subscribe(source.Handle);
        }
        IntPtr PowerMessage(IntPtr hwnd,int msg,IntPtr wp,IntPtr lp,ref bool handled) {
            if(msg==0x218) {
                if(wp.ToInt32()==0x8013) Session.Power(lp);
                if(wp.ToInt32()==4) Session.Unsubscribe();
                if(wp.ToInt32()==18 || wp.ToInt32()==7) Session.Subscribe(hwnd);
            }
            return IntPtr.Zero;
        }
        void UpdateCloseLabel() {
            closeLabel.Text="点击 × 时 · "+(history.closeAction==History.Tray?"收起到托盘":
                history.closeAction==History.Exit?"退出程序":"每次询问");
        }
        void ShowCloseOptions(bool settings) {
            editingCloseAction=settings;
            closeHeading.Text=settings?"点击 × 时":"关闭连接守望？";
            chooseAsk.Background=history.closeAction==History.Ask?Brush("#EAF2FF"):Brushes.Transparent;
            chooseTray.Background=!settings || history.closeAction==History.Tray?Brush("#EAF2FF"):Brushes.Transparent;
            chooseExit.Background=history.closeAction==History.Exit?Brush("#FCE8E6"):Brushes.Transparent;
            chooseAsk.Visibility=settings?Visibility.Visible:Visibility.Collapsed;
            rememberClose.Visibility=settings?Visibility.Collapsed:Visibility.Visible;
            rememberClose.IsChecked=false;
            closeError.Visibility=Visibility.Collapsed;
            dashboard.IsEnabled=false;
            closeOverlay.Visibility=Visibility.Visible;
            cancelClose.Focus();
        }
        void DismissCloseOptions() {
            if(closeOverlay.Visibility!=Visibility.Visible) return;
            closeOverlay.Visibility=Visibility.Collapsed;
            dashboard.IsEnabled=true;
            if(editingCloseAction) closeSettings.Focus();
            else if(intervalPanel.IsVisible) minutes.Focus();
        }
        void ChooseCloseAction(string choice) {
            if(editingCloseAction || rememberClose.IsChecked==true) {
                try { history.SetCloseAction(choice); }
                catch(Exception) { closeError.Visibility=Visibility.Visible; return; }
                UpdateCloseLabel();
            }
            DismissCloseOptions();
            if(editingCloseAction) return;
            if(choice==History.Tray) Hide();
            else if(choice==History.Exit) ExitProgram();
        }
        void ExitProgram() {
            if(closing) return;
            closing=true;
            // Only a confirmed exit arms this background thread. It dies with
            // the process on normal shutdown. A stuck callback cannot strand
            // the tray-less instance, even if the UI dispatcher stops pumping.
            new Thread(delegate() {
                Thread.Sleep(ExitTimeoutMs);
                Environment.Exit(0);
            }) { IsBackground=true, Name="LocalWatch exit timeout" }.Start();
            enabled=false;
            timer.Stop();
            running.Cancel();
            statusLifetime.Cancel();
            // Shutdown posts a dispatcher operation, letting a menu click
            // finish before the window and the NotifyIcon are disposed.
            Application.Current.Shutdown();
        }
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e) {
            base.OnClosing(e);
            if(e.Cancel || closing) return;
            if(history.closeAction==History.Exit) { ExitProgram(); return; }
            e.Cancel=true;
            if(history.closeAction==History.Tray)
                Dispatcher.BeginInvoke(new Action(delegate { if(!closing) Hide(); }));
            else ShowCloseOptions(false);
        }
        protected override void OnClosed(EventArgs e) {
            try {
                ExitProgram();
                Session.Unsubscribe();
                if(source!=null && !source.IsDisposed) source.RemoveHook(PowerMessage);
                trayMenu.IsOpen=false;
            } finally {
                try { tray.Visible=false; }
                finally {
                    try { tray.Dispose(); }
                    finally { base.OnClosed(e); }
                }
            }
        }
        void RestoreWindow() { trayMenu.IsOpen=false; DismissCloseOptions(); Show(); WindowState=WindowState.Normal; Activate(); }
        void EditInterval(bool show) {
            intervalError.Visibility=Visibility.Collapsed;
            intervalPanel.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            if(!show) { editPeriod.Focus(); return; }
            minutes.Text=history.checkIntervalMinutes.ToString();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                if(!intervalPanel.IsVisible) return;
                intervalPanel.BringIntoView();
                minutes.Focus();
                minutes.SelectAll();
            }));
        }
        void SaveInterval() {
            int value;
            if(!Int32.TryParse(minutes.Text.Trim(),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out value) || value<1 || value>History.MaxInterval) {
                intervalError.Text="请输入 1 到 1440 之间的整数。";
                intervalError.Visibility=Visibility.Visible;
                minutes.Focus();
                minutes.SelectAll();
                return;
            }
            try { history.SetInterval(value); }
            catch (Exception) {
                intervalError.Text="未能保存。请检查程序目录是否可写，原间隔仍然生效。";
                intervalError.Visibility=Visibility.Visible;
                return;
            }
            nextCheck=DateTime.UtcNow.AddMinutes(value);
            EditInterval(false);
            UpdateLabels();
            Note("已保存检查间隔，每 "+value+" 分钟一次。下次检查 "+nextCheck.ToLocalTime().ToString("MM-dd HH:mm:ss"));
        }
        void SetTip(string message,bool warning) {
            feedback.Text=message;
            tip.Background=warning?Brush("#FFF1D6"):Brush("#F1F6FF");
            feedback.Foreground=warning?Brush("#814807"):Brush("#294969");
        }
        static SolidColorBrush Brush(string color) {
            var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            b.Freeze(); return b;
        }
        void Toggle() {
            if(!enabled && History.SchedulerMayRun()) {
                SetTip("请先暂停 Codex 的 VS Code 定时任务。原任务仍在运行或状态无法确认。",true);
                return;
            }
            enabled=!enabled;
            SetTip(enabled?"本地点击已启用。UU 被控期间，键鼠空闲满 15 分钟才允许亮屏点击。":Hint,false);
            if (!enabled) { running.Cancel(); running=new CancellationTokenSource(); }
            toggle.Content=enabled?"停止本地点击":"启用本地点击";
            nextCheck=DateTime.UtcNow.AddMinutes(history.checkIntervalMinutes);
            Note(enabled?"已启用本地点击，"+history.checkIntervalMinutes+" 分钟后首次检查。":"已停止本地点击，继续只读监测。");
            UpdateLabels();
        }
        async void ReadPanel() {
            updatingPanel=true;
            try {
                var value=await Task.Run(()=>Displays.PhysicalStatus());
                if(!closing) physical.Text=value;
            } catch { if(!closing) physical.Text="未知"; }
            finally { updatingPanel=false; nextPanel=DateTime.UtcNow.AddSeconds(30); }
        }
        async void ReadRemote() {
            updatingRemote=true;
            try {
                var current=await Task.Run(()=>RemoteState.Read(statusLifetime.Token));
                if(closing) return;
                lastRemote=current;
                virtualDisplay.Text=current.Virtual;
            } catch { lastRemote=null; }
            finally { updatingRemote=false; nextRemote=DateTime.UtcNow.AddSeconds(10); }
            if(!closing) RenderRemote();
        }
        void RenderRemote() {
            uint stamp,elapsed;
            bool ok=RemoteState.Input(out stamp,out elapsed);
            bool recent=!ok || elapsed<RemoteState.IdleMinutes*60000U;
            bool fresh=lastRemote!=null && lastRemote.Fresh;
            string status=fresh?lastRemote.Summary:updatingRemote?"正在检测":"未知";
            if(fresh && lastRemote.Kind==RemoteKind.Streaming)
                status+=recent?" · 防打扰":" · 已达空闲阈值";
            if(!fresh && lastRemote!=null) virtualDisplay.Text="状态待更新";
            remote.Text=status;
            idle.Text=RemoteState.IdleText();
        }
        void UpdateStatus() {
            if(!IsVisible || closing) return;
            if(!updatingRemote && DateTime.UtcNow>=nextRemote) ReadRemote();
            if(!updatingPanel && DateTime.UtcNow>=nextPanel) ReadPanel();
            RenderRemote();
        }
        void UpdateLabels() {
            string current=enabled?"本地点击已启用":"只读监测";
            if(mode.Text!=current) {
                mode.Text=current;
                mode.Foreground=enabled?Brush("#116737"):Brush("#174EA6");
                modeDot.Fill=mode.Foreground;
                badge.Background=enabled?Brush("#D6F3E1"):Brush("#DCE9FF");
            }
            var next=nextCheck.ToLocalTime();
            schedule.Text=next.ToString("HH:mm:ss");
            nextLabel.Text="下次桌面检查 · "+(next.Date==DateTime.Today?"今天":next.Date==DateTime.Today.AddDays(1)?"明天":next.ToString("MM-dd"));
            period.Text="每 "+history.checkIntervalMinutes+" 分钟";
            screen.Text=Session.Display;
            UpdateStatus();
            logout.Text=String.IsNullOrEmpty(history.lastLogoutLocal)?"暂无记录":history.lastLogoutLocal;
            string at=history.lastCheckUtc==default(DateTime)?"":history.lastCheckUtc.ToLocalTime().ToString("MM-dd HH:mm")+"   ";
            result.Text=at+Readable(history.lastResult);
        }
        static string Readable(string message) {
            if(message.EndsWith("光标移动 / 移动")) message=message.Substring(0,message.Length-5);
            return message.Replace("只读 · 跳过 · ","只读检查 · ").Replace(" / 静止"," · 光标静止").Replace(" / 移动"," · 光标移动").Replace(" / 未知"," · 光标状态未知");
        }
        public sealed class Activity {
            public string Time {get;set;}
            public string Message {get;set;}
            public SolidColorBrush Dot {get;set;}
        }
        void Note(string message) {
            var color=message.Contains("故障")||message.Contains("检测到无操作注销")?"#C5221F":
                message.Contains("成功")||message=="检测到可用网络接口"?"#188038":"#669DF6";
            events.Items.Insert(0,new Activity { Time=DateTime.Now.ToString("HH:mm:ss"), Message=Readable(message), Dot=Brush(color) });
            if(events.Items.Count>150) events.Items.RemoveAt(events.Items.Count-1);
        }
        void Notify(string message) {
            SetTip(message,true);
            tray.ShowBalloonTip(8000,"连接守望",message,Forms.ToolTipIcon.Warning);
        }
        async void ReadSsh() {
            if(readingSsh || closing || DateTime.UtcNow<nextSsh) return;
            readingSsh=true;
            SshStatus status;
            try { status=await Task.Run(()=>SshMonitor.Read()); }
            catch { status=new SshStatus(SshPhase.Unknown); }
            finally { readingSsh=false; nextSsh=DateTime.UtcNow.AddSeconds(10); }
            if(closing) return;
            sshLabel.Text=status.Label;
            sshLabel.Foreground=Brush(status.Phase==SshPhase.Connected?"#137333":
                status.Phase==SshPhase.Absent?"#536170":"#925000");
            sshReason.Text=status.Detail;
            sshTime.Text="上次检查  "+DateTime.Now.ToString("HH:mm:ss");
            string line="SSH · nwafu · "+status.Label;
            if(lastSsh!=status.Label) {
                lastSsh=status.Label;
                Note(line);
                try { History.Write(line); }
                catch { SetTip("SSH 状态未能写入本机日志。",true); }
            }
            if(sshMonitor.ShouldWarn(status.Phase,DateTime.UtcNow))
                tray.ShowBalloonTip(8000,"连接守望 · SSH",line+"。"+status.Detail,Forms.ToolTipIcon.Warning);
        }
        void Tick() {
            if(closing) return;
            ReadSsh();
            UpdateLabels();
            if(busy) return;
            bool due=DateTime.UtcNow>=nextCheck;
            if(due) nextCheck=DateTime.UtcNow.AddMinutes(history.checkIntervalMinutes);
            if(due || DateTime.UtcNow>=nextScan) Run(due && enabled,due);
        }
        async void Run(bool allowClick,bool desktop) {
            if(busy || closing) return;
            busy=true; check.IsEnabled=false;
            var token=running.Token;
            try {
                var now=DateTime.UtcNow;
                nextScan=now.AddMinutes(1);

                var scan=await Task.Run(()=>History.ReadEvents(history.lastScanUtc,history.lastLogoutLocal));
                if(closing) return;
                string link;
                try { link=NetworkInterface.GetIsNetworkAvailable()?"检测到可用网络接口":"未检测到可用网络接口"; }
                catch { link="网络接口状态未知"; }
                net.Text=link=="检测到可用网络接口"?"可用":link=="未检测到可用网络接口"?"未检测到可用接口":"未知";
                net.Foreground=link=="检测到可用网络接口"?Brush("#137333"):Brush("#925000");
                if(network!=link) { Note(link); History.Write(link); network=link; }
                logs.Text=scan.Issue==""?"已读取   "+DateTime.Now.ToString("HH:mm:ss"):scan.Issue;
                lastSync.Text="每分钟读取日志";
                logs.Foreground=scan.Issue==""?Brush("#1F1F1F"):Brush("#925000");
                if(scan.Issue!=issue) { issue=scan.Issue; Note(issue==""?"日志读取已恢复":issue); History.Write(logs.Text); }
                if(scan.Issue=="") history.lastScanUtc=scan.Started;
                foreach(var stamp in scan.Found) {
                    history.lastLogoutLocal=stamp;
                    Note("检测到无操作注销 "+stamp);
                    History.Write("noOperation "+stamp+" "+history.PriorOutcome(stamp));
                }
                if(scan.Found.Count>0) Notify(history.lastLogoutLocal+" 发生无操作注销。"+history.PriorOutcome(history.lastLogoutLocal)+"。建议联系网络管理员评估超时设置。");
                history.Save();
                if(!desktop) return;
                if(allowClick && History.SchedulerMayRun()) {
                    if(enabled) Toggle();
                    Notify("原任务已启用或状态无法确认，已停止本地点击。");
                    Record("跳过 · 原定时任务可能运行"); return;
                }
                string motion="未知";
                string outcome=await Task.Run(()=>Session.Inspect(token,allowClick,history,out motion));
                if(closing) return;
                Record((allowClick?(outcome??"跳过"):"只读 · "+(outcome??"满足初步条件"))+" / "+motion);
            } catch(OperationCanceledException) { if(!closing) Note("本轮检查已取消"); }
              catch(Exception e) {
                if (!closing) {
                    if(enabled) Toggle();
                    Notify("检查未完成，点击已关闭。请检查程序目录及文件权限。"+e.GetType().Name);
                    nextScan=DateTime.UtcNow.AddMinutes(1);
                }
            } finally { busy=false; if(!closing) { check.IsEnabled=true; UpdateLabels(); } }
        }
        void Record(string outcome) {
            history.lastCheckUtc=DateTime.UtcNow;
            history.lastResult=outcome;
            if(!outcome.StartsWith("只读")) {
                history.lastLocalCheckUtc=history.lastCheckUtc;
                history.lastLocalOutcome=outcome;
            }
            if(outcome.StartsWith("故障") || outcome.StartsWith("跳过 · 无法定位")) {
                history.faultCount=history.lastFault==outcome?history.faultCount+1:1;
                history.lastFault=outcome;
                if(history.faultCount>=2 && history.lastNotifiedFault!=outcome) {
                    Notify("连续两次检查异常    "+outcome); history.lastNotifiedFault=outcome;
                }
            } else if(outcome.StartsWith("成功")) {
                history.lastFault=history.lastNotifiedFault=""; history.faultCount=0;
            }
            history.Save();
            History.Write("screen="+Session.Display+" "+outcome);
            Note(outcome);
        }
    }
}
