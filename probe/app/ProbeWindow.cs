using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Fast.Look;

namespace Fast.Probe;

/// <summary>Five questions that only the computer they are asked on can answer. The results fit on one photo.</summary>
[SupportedOSPlatform("windows")]
internal sealed class ProbeWindow : Window
{
    private readonly Row _isolation, _consent, _clipboard, _hotkey, _typing;
    private readonly TextBox _text = new()
    {
        PlaceholderText = "在這裡打字", Width = 420, MinHeight = Shared.Control, FontSize = Shared.Title, AcceptsReturn = false,
    };
    private readonly Button _ask;
    private readonly TextBlock _saved = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly string _system = $"Windows {Environment.OSVersion.Version}，{Native.Screens} 個螢幕，FastProbe {typeof(ProbeWindow).Assembly.GetName().Version!.ToString(3)}";
    private string _screen = "";
    private int _pressed, _pressedInRemote, _pressedInOther;
    private bool _listening;

    /// <param name="report">A file that gets the results as they change, for the automatic checks.</param>
    public ProbeWindow(string? report = null)
    {
        _isolation = new Row(1, "隔離執行", "自動進行，約一分鐘內完成。確認這台電腦能不能把讀檔案的程式關進沒有權限的隔離區。");
        _consent = new Row(2, "系統管理員同意", "按「測試」，Windows 會詢問是否允許變更，請按「是」。只確認能不能取得同意，不會改任何設定。", _ask = Row.Tool("測試", AskConsent));
        _clipboard = new Row(3, "剪貼簿與擷取螢幕", "切換到任何其他程式（例如記事本），選一段字按 Ctrl+C，再回到這裡。內容不會顯示，也不會儲存。");
        _hotkey = new Row(4, "遠端桌面全螢幕時的快速鍵", "開啟遠端桌面並切到全螢幕，按 Ctrl+Alt+空白鍵，再回到這裡看結果。如果 FastFiles 開著，請先完全結束它。",
            Row.Tool("全螢幕時按了沒有反應", NotHeard));
        _typing = new Row(5, "注音與倉頡", "在下面用注音打一句、再用倉頡打一句。看看選字窗的位置，然後按符合的按鈕。", _text,
            Row.Tool("都正常", () => Typed(Mark.Good, "都正常")),
            Row.Tool("選字窗位置不對", () => Typed(Mark.Unclear, "選字窗位置不對")),
            Row.Tool("有一種打不出來", () => Typed(Mark.Bad, "有一種打不出來")));

        var rows = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        rows.Children.Add(new TextBlock { Text = "請依序做完五項，再把這個視窗拍下來", FontSize = Shared.Large, FontWeight = FontWeight.SemiBold });
        rows.Children.Add(new TextBlock { Text = "這支小程式不連網路、不改設定，用完可以直接刪除。", Foreground = Row.Brush(Palette.Light.Muted) });
        rows.Children.AddRange([_isolation, _consent, _clipboard, _hotkey, _typing]);
        var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        end.Children.AddRange([Row.Tool("複製結果", Copy), Row.Tool("存成文字檔", Save), _saved]);
        rows.Children.Add(end);
        rows.Children.Add(new TextBlock { Text = _system, FontSize = Shared.Small, Foreground = Row.Brush(Palette.Light.Muted) });

        Title = "FastProbe 電腦檢查";
        (Width, SizeToContent, CanResize) = (760, SizeToContent.Height, true);
        (Background, Foreground) = (Row.Brush(Palette.Light.Back), Row.Brush(Palette.Light.Ink));
        (FontFamily, FontSize) = (new FontFamily(Shared.FontMain), Shared.Text);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = new ScrollViewer { Content = rows };
        Opened += async (_, _) => await Begin();
        if (report is not null) DispatcherTimer.Run(() => Keep(report), TimeSpan.FromMilliseconds(500));
    }

    private bool Keep(string report)
    {
        try
        {
            // Under another name first, so that the file is never read half written.
            File.WriteAllText(report + ".part", Report, new System.Text.UTF8Encoding(true));
            File.Move(report + ".part", report, true);
        }
        // Somebody is reading it; the next time will do.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return true;
    }

    // An exception that leaves one of these would end the program, so each question shows its own.
    private async Task Begin()
    {
        nint window = 0;
        Check(_hotkey, () =>
        {
            window = TryGetPlatformHandle()!.Handle;
            Win32Properties.AddWndProcHookCallback(this, OnMessage);
            var error = Native.TakeHotkey(window);
            const int alreadyTaken = 1409;
            _listening = error == 0;
            if (_listening) _hotkey.Say(Mark.Waiting, "等待按鍵");
            else _hotkey.Say(Mark.Unclear, error == alreadyTaken ? "這組按鍵已被其他程式占用。請結束 FastFiles 後重新開啟本程式" : $"無法登記按鍵，代碼 {error}");
        });
        Check(_clipboard, () =>
        {
            _screen = Native.DesktopHasContent() switch
            {
                true => "可以擷取螢幕",
                false => "擷取螢幕只得到單一顏色，可能被擋下",
                null => "不能擷取螢幕",
            };
            if (Native.WatchClipboard(window)) _clipboard.Say(Mark.Waiting, $"{_screen}；剪貼簿等待複製");
            else _clipboard.Say(Mark.Bad, $"{_screen}；不能監看剪貼簿");
        });
        try { await CheckIsolation(); }
        catch (Exception e) { Failed(_isolation, e); }
    }

    private static void Check(Row row, Action check)
    {
        try { check(); }
        catch (Exception e) { Failed(row, e); }
    }

    private static void Failed(Row row, Exception e) => row.Say(Mark.Unclear, $"檢查失敗（{Why(e)}）");

    // Not the message, which can hold paths.
    private static string Why(Exception e) => $"{e.GetType().Name} 0x{e.HResult:X8}";

    private async Task CheckIsolation()
    {
        var folder = AppContext.BaseDirectory;
        if (Native.IsOnServer(folder))
        {
            _isolation.Say(Mark.Unclear, "請先把整個資料夾複製到本機磁碟再執行");
            return;
        }
        if (!File.Exists(IsolationCheck.Reader))
        {
            _isolation.Say(Mark.Unclear, "找不到 reader 資料夾。請先把整個壓縮檔解開再執行");
            return;
        }
        _isolation.Say(Mark.Waiting, "測試中");
        var (results, notShown) = await IsolationCheck.Run();
        var lines = results.Select(IsolationCheck.Describe).ToList();
        if (notShown.Count > 0) lines.Add($"這台電腦平常就做不到：{string.Join("、", notShown)}");
        _isolation.Say(Findings.Overall(results), string.Join(Environment.NewLine, lines));
    }

    private nint OnMessage(nint window, uint message, nint first, nint second, ref bool handled)
    {
        if (message == Native.HotkeyPressed)
        {
            // Asked at once: a moment later something else may be in front.
            var (covers, remote) = Native.Foreground();
            _pressed++;
            if (covers && remote) _pressedInRemote++;
            else if (covers) _pressedInOther++;
            if (_pressedInRemote > 0) _hotkey.Say(Mark.Good, $"有效，全螢幕時收到 {_pressedInRemote} 次");
            else if (_pressedInOther > 0)
                _hotkey.Say(Mark.Unclear, $"全螢幕時收到 {_pressedInOther} 次（前景不是 Windows 內建的遠端桌面）。請在遠端桌面全螢幕時再按一次");
            else _hotkey.Say(Mark.Waiting, $"平常有效（{_pressed} 次）。請在遠端桌面全螢幕時再按一次");
            handled = true;
        }
        else if (message == Native.ClipboardChanged)
        {
            // Not from inside the message: the program that copied may still hold the clipboard.
            DispatcherTimer.RunOnce(() => Check(_clipboard, () =>
            {
                var (other, readable) = Native.LookAtClipboard(window);
                if (!other) return;
                if (readable) _clipboard.Say(_screen.StartsWith("可以", StringComparison.Ordinal) ? Mark.Good : Mark.Unclear, $"{_screen}；收到複製通知，也讀得到文字");
                else if (_clipboard.IsWaiting) _clipboard.Say(Mark.Unclear, $"{_screen}；收到複製通知，但讀不到文字（請複製一段字再試）");
            }), TimeSpan.FromMilliseconds(200));
        }
        return 0;
    }

    private async void AskConsent()
    {
        _consent.Say(Mark.Waiting, "等待你在 Windows 的詢問視窗回答");
        // Another press would ask a second time.
        _ask.IsEnabled = false;
        try
        {
            using var raised = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--raised") { UseShellExecute = true, Verb = "runas" })!;
            await raised.WaitForExitAsync();
            if (raised.ExitCode == 0) _consent.Say(Mark.Good, "可以取得系統管理員權限");
            else _consent.Say(Mark.Bad, "程式有啟動，但沒有拿到系統管理員權限");
        }
        catch (Win32Exception e)
        {
            const int cancelled = 1223;
            if (e.NativeErrorCode == cancelled) _consent.Say(Mark.Unclear, "沒有取得同意（在詢問視窗按了否，或被電腦的規定擋下）");
            else _consent.Say(Mark.Bad, $"不能要求系統管理員權限，代碼 {e.NativeErrorCode}");
        }
        catch (Exception e) { Failed(_consent, e); }
        finally { _ask.IsEnabled = true; }
    }

    private void NotHeard()
    {
        // Without the keys there is nothing to hear, and what has arrived in full screen is not taken back.
        if (_listening && _pressedInRemote == 0) _hotkey.Say(Mark.Bad, $"全螢幕時沒有反應（其他時候收到 {_pressed} 次）");
    }

    private void Typed(Mark mark, string answer)
    {
        var count = (_text.Text ?? "").Count(c => c is >= '\u3400' and <= '\u9FFF');
        if (count == 0 && mark == Mark.Good) _typing.Say(Mark.Unclear, "輸入框裡還沒有中文字，請先打一句");
        else _typing.Say(mark, $"{answer}（收到 {count} 個中文字）");
    }

    private string Report => string.Join(Environment.NewLine, new[] { _isolation, _consent, _clipboard, _hotkey, _typing }.Select(r => r.Report).Append(_system));

    private async void Copy()
    {
        try
        {
            await Clipboard!.SetTextAsync(Report);
            _saved.Text = "已複製";
        }
        // Another program may be holding the clipboard.
        catch (Exception e) { _saved.Text = $"檢查失敗（{Why(e)}），請改用「存成文字檔」"; }
    }

    private void Save()
    {
        const string name = "檢查結果.txt";
        try
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, name), Report, new System.Text.UTF8Encoding(true));
            _saved.Text = $"已存到程式資料夾：{name}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _saved.Text = "這個資料夾不能寫入，請改用「複製結果」"; }
    }
}
