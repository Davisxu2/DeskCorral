using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Services;
using DeskCorral.Views.Controls;

namespace DeskCorral.Views;

public partial class FenceWindow
{
    private void StartClockTimer()
    {
        SubscribeClockSystemEvents();
        UpdateClockDisplay(force: true);

        _clockTimer?.Stop();
        _clockTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        _clockTimer.Tick += (_, _) =>
        {
            UpdateClockDisplay(force: false);
            ScheduleNextClockTick();
        };
        ScheduleNextClockTick();
    }

    private void SubscribeClockSystemEvents()
    {
        if (_clockSystemEventsSubscribed) return;
        SystemEvents.TimeChanged += OnSystemTimeChanged;
        SystemEvents.SessionSwitch += OnClockSessionSwitch;
        _clockSystemEventsSubscribed = true;
    }

    private void UnsubscribeClockSystemEvents()
    {
        if (!_clockSystemEventsSubscribed) return;
        SystemEvents.TimeChanged -= OnSystemTimeChanged;
        SystemEvents.SessionSwitch -= OnClockSessionSwitch;
        _clockSystemEventsSubscribed = false;
    }

    private void OnSystemTimeChanged(object? sender, EventArgs e)
    {
        if (_allowClose) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_allowClose || Data.Kind != FenceKind.Clock) return;
            UpdateClockDisplay(force: true);
            ScheduleNextClockTick();
        });
    }

    private void OnClockSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (_allowClose) return;
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                _clockPausedForLock = true;
                _clockTimer?.Stop();
            });
        }
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                _clockPausedForLock = false;
                if (!_allowClose && Data.Kind == FenceKind.Clock)
                {
                    UpdateClockDisplay(force: true);
                    ScheduleNextClockTick();
                }
            });
        }
    }

    private TimeSpan ComputeAlignedClockInterval(DateTime now)
    {
        if (Data.ClockShowSeconds)
        {
            int msUntilNextSec = 1000 - now.Millisecond + 15;
            return TimeSpan.FromMilliseconds(Math.Clamp(msUntilNextSec, 50, 1050));
        }

        int msUntilNextMin = (60 - now.Second) * 1000 - now.Millisecond + 50;
        return TimeSpan.FromMilliseconds(Math.Clamp(msUntilNextMin, 100, 60_100));
    }

    private void ScheduleNextClockTick()
    {
        if (_clockTimer == null || _allowClose) return;
        if (_manager.Settings.AreFencesHidden || _clockPausedForLock)
        {
            _clockTimer.Stop();
            return;
        }

        _clockTimer.Interval = ComputeAlignedClockInterval(DateTime.Now);
        if (!_clockTimer.IsEnabled)
        {
            _clockTimer.Start();
        }
    }

    private void UpdateClockTimerInterval()
    {
        ScheduleNextClockTick();
    }

    private void UpdateClockDisplay(bool force = false)
    {
        if (Data.Kind != FenceKind.Clock || _clockView == null) return;

        DateTime now = DateTime.Now;
        int formatFlags = (Data.ClockUse24Hour ? 2 : 0) | (Data.ClockShowSeconds ? 1 : 0);
        int timeUnits = Data.ClockShowSeconds
            ? now.Hour * 3600 + now.Minute * 60 + now.Second
            : now.Hour * 60 + now.Minute;
        long timeStamp = ((long)timeUnits << 2) | (uint)formatFlags;

        if (force || _lastClockTimeStamp != timeStamp)
        {
            _lastClockTimeStamp = timeStamp;
            // 时分大字、秒数弱化为独立小号文字（与重新设计的桌面时钟一致）
            _clockView.ClockTimeText.Text = ChineseLunarCalendarHelper.FormatTime(now, Data.ClockUse24Hour, showSeconds: false);
            _clockView.ClockSecondsText.Text = now.Second.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
            _clockView.ClockSecondsText.Visibility = Data.ClockShowSeconds ? Visibility.Visible : Visibility.Collapsed;

            string meridiem = ChineseLunarCalendarHelper.FormatMeridiem(now, Data.ClockUse24Hour);
            _clockView.ClockMeridiemText.Text = meridiem;
            _clockView.ClockMeridiemText.Visibility = string.IsNullOrEmpty(meridiem) ? Visibility.Collapsed : Visibility.Visible;
        }

        int dateStamp = (now.Year * 10000 + now.Month * 100 + now.Day) * 2 + (Data.ClockShowLunarDate ? 1 : 0);
        if (force || _lastClockDateStamp != dateStamp)
        {
            _lastClockDateStamp = dateStamp;
            _clockView.ClockGregorianText.Text = ChineseLunarCalendarHelper.FormatGregorianDate(now);

            if (Data.ClockShowLunarDate)
            {
                string lunar = ChineseLunarCalendarHelper.FormatLunarDate(now);
                _clockView.ClockLunarText.Text = lunar;
                _clockView.ClockLunarText.Visibility = string.IsNullOrEmpty(lunar) ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                _clockView.ClockLunarText.Visibility = Visibility.Collapsed;
            }
        }
    }
}
