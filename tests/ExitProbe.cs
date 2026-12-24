// Linked only into an isolated copy by exit.ps1. No mouse or keyboard injection.
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LocalWatch {
    internal sealed partial class Watch {
        static void Mark(string value) {
            File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"probe.log"),
                DateTime.Now.ToString("HH:mm:ss.fff")+" "+value+Environment.NewLine);
        }
        void InstallProbe() {
            ShowActivated=false;
            ShowInTaskbar=false;
            Opacity=0;
            string mode=Environment.GetCommandLineArgs()[1];
            Closed+=delegate {
                Mark("closed");
                if(mode=="handoff" || mode=="stuck") {
                    Mark("in-cleanup");
                    System.Threading.Thread.Sleep(mode=="stuck"?15000:1400);
                }
            };
            Application.Current.Exit+=delegate { Mark("application-exit"); };
            Dispatcher.ShutdownFinished+=delegate { Mark("dispatcher-stopped"); };
            Loaded+=delegate {
                Mark("loaded "+mode);
                After(250,delegate {
                    if(enabled) throw new InvalidOperationException("Not read-only");
                    if(mode=="layout") {
                        VerifyLayout();
                    } else if(mode=="direct") {
                        history.closeAction=History.Exit;
                        Mark("exit-request");
                        Close();
                    } else if(mode=="ask") {
                        history.closeAction=History.Ask;
                        Close();
                        if(!closeOverlay.IsVisible) throw new InvalidOperationException("Missing prompt");
                        Mark("exit-request");
                        chooseExit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    } else {
                        history.closeAction=History.Tray;
                        Close();
                        After(200,delegate {
                            if(IsVisible || !tray.Visible) throw new InvalidOperationException("Not hidden in tray");
                            Mark("hidden");
                            if(mode=="dismiss" || mode=="commands") {
                                CheckMenu(mode,0);
                            } else if(mode=="popup") {
                                trayMenu.Opacity=0;
                                trayMenu.IsOpen=true;
                                After(250,delegate {
                                    if(!trayMenu.IsOpen) throw new InvalidOperationException("No popup");
                                    Mark("exit-request");
                                    var peer=new System.Windows.Automation.Peers.MenuItemAutomationPeer(trayMenu.exit);
                                    var invoke=(System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke);
                                    invoke.Invoke();
                                });
                            } else if(mode=="restore") {
                                After(7000,delegate { Mark("restore-timeout"); ProbeExit(); });
                                IsVisibleChanged+=delegate {
                                    if(IsVisible) { Mark("restored"); After(250,ProbeExit); }
                                };
                            } else After(mode=="idle"?5200:150,ProbeExit);
                        });
                    }
                });
            };
        }
        void CheckMenu(string mode,int step) {
            trayMenu.Opacity=0;
            trayMenu.IsOpen=true;
            After(200,delegate {
                if(!trayMenu.IsOpen) throw new InvalidOperationException("Popup closed too early");
                if(mode=="commands") {
                    var item=step==0?trayMenu.open:trayMenu.settings;
                    var label=((DockPanel)item.Header).Children[1];
                    label.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                        System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,System.Windows.Input.MouseButton.Left)
                        { RoutedEvent=System.Windows.Input.Mouse.PreviewMouseDownEvent });
                    if(!trayMenu.IsOpen) throw new InvalidOperationException("Command treated as blank");
                    var peer=new System.Windows.Automation.Peers.MenuItemAutomationPeer(item);
                    ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();
                } else if(step==0) {
                    trayMenu.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                        System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,System.Windows.Input.MouseButton.Left)
                        { RoutedEvent=System.Windows.Input.Mouse.PreviewMouseDownEvent });
                } else {
                    // Switch foreground to a different window without touching the mouse.
                    Show();
                    Activate();
                    Mark("main-active="+IsActive);
                }
                After(250,delegate {
                    Mark(mode+" step="+step+" open="+trayMenu.IsOpen+" visible="+IsVisible);
                    if(trayMenu.IsOpen || closing || !tray.Visible) throw new InvalidOperationException("Menu not dismissed");
                    if(mode=="commands" && (!IsVisible || intervalPanel.IsVisible!=(step==1)))
                        throw new InvalidOperationException("Unexpected command result");
                    if(mode=="dismiss" && (IsVisible!=(step==1) || intervalPanel.IsVisible))
                        throw new InvalidOperationException("Unintended action");
                    if(step==0) {
                        Hide();
                        After(150,delegate { CheckMenu(mode,1); });
                    } else { Mark(mode+"-pass"); ProbeExit(); }
                });
            });
        }
        static void ToggleHeader(Expander section) {
            section.ApplyTemplate();
            var button=(System.Windows.Controls.Primitives.ToggleButton)section.Template.FindName("sectionButton",section);
            var peer=new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(button);
            ((System.Windows.Automation.Provider.IToggleProvider)peer).Toggle();
        }
        void VerifyLayout() {
            if(sshDetails.IsExpanded || uuDetails.IsExpanded || activityDetails.IsExpanded || activityScroll.IsVisible)
                throw new InvalidOperationException("Details must start collapsed");
            ToggleHeader(sshDetails);
            UpdateLayout();
            if(!sshSetup.IsVisible || uuDetails.IsExpanded || activityDetails.IsExpanded)
                throw new InvalidOperationException("SSH details expansion");
            ToggleHeader(sshDetails);
            UpdateLayout();
            double original=ActualHeight;
            for(int i=0;i<24;i++) Note("layout probe "+i);
            ToggleHeader(uuDetails);
            After(200,delegate {
                if(!physical.IsVisible || activityScroll.IsVisible) throw new InvalidOperationException("UU expansion");
                ToggleHeader(activityDetails);
                After(200,delegate {
                    if(!physical.IsVisible || !activityScroll.IsVisible || activityScroll.ScrollableHeight<=0)
                        throw new InvalidOperationException("Activity scroll area");
                    Mark("height "+original+" -> "+ActualHeight+" range "+activityScroll.ScrollableHeight);
                    activityScroll.ScrollToEnd();
                    ToggleHeader(uuDetails);
                    After(200,delegate {
                        if(physical.IsVisible || activityScroll.VerticalOffset<=0 || !activityScroll.IsVisible)
                            throw new InvalidOperationException("Independent scrolling");
                        ToggleHeader(activityDetails);
                        After(200,delegate {
                            if(activityScroll.IsVisible || Math.Abs(original-ActualHeight)>3)
                                throw new InvalidOperationException("Layout not restored");
                            Mark("layout-pass");
                            ProbeExit();
                        });
                    });
                });
            });
        }
        void ProbeExit() {
            Mark("exit-request");
            trayMenu.exit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        static void After(int ms,Action action) {
            var delay=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(ms)};
            delay.Tick+=delegate { delay.Stop(); action(); };
            delay.Start();
        }
    }
}
