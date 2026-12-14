using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using VsAgentic.Services.Dictation;

namespace VsAgentic.VSExtension.ToolWindows;

public partial class ChatSessionControl
{
    private WaveRecorder? _recorder;
    private bool _transcribing;
    private CancellationTokenSource? _transcribeCts;

    // The bars beside the microphone: each tick the newest level enters on the
    // right and the rest move left, so the row reads as a moving waveform.
    private const int MeterBars = 9;
    private const double MeterMin = 3, MeterMax = 18;
    private readonly System.Windows.Threading.DispatcherTimer _meterTimer =
        new(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(55) };
    private readonly double[] _meterLevels = new double[MeterBars];
    private System.Windows.Shapes.Rectangle[]? _meterBars;

    private void StartMeter()
    {
        if (_meterBars is null)
        {
            _meterBars = new System.Windows.Shapes.Rectangle[MeterBars];
            for (var i = 0; i < MeterBars; i++)
            {
                _meterBars[i] = new System.Windows.Shapes.Rectangle
                {
                    Width = 3,
                    Height = MeterMin,
                    RadiusX = 1.5,
                    RadiusY = 1.5,
                    Margin = new Thickness(1, 0, 1, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Fill = Brushes.Red,
                };
                DictationMeter.Children.Add(_meterBars[i]);
            }
            _meterTimer.Tick += (_, _) => TickMeter();
        }

        Array.Clear(_meterLevels, 0, _meterLevels.Length);
        DictationMeter.Visibility = Visibility.Visible;
        _meterTimer.Start();
    }

    private void StopMeter()
    {
        _meterTimer.Stop();
        DictationMeter.Visibility = Visibility.Collapsed;
    }

    private void TickMeter()
    {
        var level = _recorder?.Level ?? 0;
        // Speech peaks at a fraction of full scale; the root lifts quiet speech
        // so the bars move for a normal voice, not only a loud one.
        var shaped = Math.Min(1.0, Math.Sqrt(level) * 1.6);

        Array.Copy(_meterLevels, 1, _meterLevels, 0, MeterBars - 1);
        _meterLevels[MeterBars - 1] = shaped;
        for (var i = 0; i < MeterBars; i++)
            _meterBars![i].Height = MeterMin + (MeterMax - MeterMin) * _meterLevels[i];
    }

    private void DictationButton_Click(object sender, RoutedEventArgs e) => ToggleDictation();

    private void ToggleDictation()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (_transcribing) return;
        if (_recorder is { IsRecording: true })
        {
            FinishDictation();
            return;
        }

        var settings = VsAgenticPackage.GetSpeechSettings();
        if (SpeechToTextFactory.Create(settings) is null)
        {
            // Not set up yet: the page where it is done is the useful answer.
            VsAgenticPackage.ShowDictationOptions();
            return;
        }

        var recorder = new WaveRecorder();
        try
        {
            _recorder = recorder;
            // Only this recording may be ended: by the time the dispatcher runs
            // this, it may be finished and a new one started.
            recorder.LimitReached += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ReferenceEquals(_recorder, recorder) && recorder.IsRecording) FinishDictation();
            }));
            recorder.Start();
        }
        catch (SpeechToTextException ex)
        {
            recorder.Dispose();
            _recorder = null;
            if (ex.MicrophoneRefused)
                OfferMicrophoneSettings(ex.Message + " Another program may be using it, or Windows may be blocking it for desktop apps.");
            else
                ShowDictationError(ex.Message);
            InputTextBox.Focus();
            return;
        }

        SetDictationState(recording: true);
        InputTextBox.Focus();
    }

    // The window is closed (from Shutdown, not Unloaded, which tabbing away
    // also raises): nothing may keep recording or turning bars. Safe to call
    // twice and with no recording. No focus here: the window is going away.
    private void AbortDictation()
    {
        try { _transcribeCts?.Cancel(); }
        catch (ObjectDisposedException) { }

        var recorder = _recorder;
        _recorder = null;
        if (recorder is not null)
        {
            try { recorder.Stop(); }
            catch (Exception) { }
            try { recorder.Dispose(); }
            catch (Exception) { }
        }

        if (!_transcribing) SetDictationState(recording: false);
    }

    private async void FinishDictation()
    {
        var recorder = _recorder;
        if (recorder is null) return;
        _recorder = null;

        byte[] wav;
        bool silent;
        try
        {
            wav = recorder.Stop();
            silent = recorder.WasSilent;
        }
        catch (ObjectDisposedException)
        {
            SetDictationState(recording: false);
            InputTextBox.Focus();
            return;
        }
        finally
        {
            recorder.Dispose();
        }

        var settings = VsAgenticPackage.GetSpeechSettings();
        var service = SpeechToTextFactory.Create(settings);

        // Under a second is a mis-click, not a prompt: 44-byte header + 16000 B/s * 2.
        if (service is null || wav.Length < 44 + 32000)
        {
            SetDictationState(recording: false);
            InputTextBox.Focus();
            return;
        }

        // Not one sample above zero: no real microphone is that quiet. Windows
        // records this when it blocks desktop apps from the microphone, and
        // the Whisper models turn silence into invented text ("Thank you.").
        if (silent)
        {
            SetDictationState(recording: false);
            OfferMicrophoneSettings("The microphone recorded only silence, so nothing was sent. " +
                "Windows may be blocking it for desktop apps, or it is muted.");
            InputTextBox.Focus();
            return;
        }

        // The caret is fixed now: typing while the service works must not move the insertion point.
        var caret = Math.Min(InputTextBox.CaretIndex, (InputTextBox.Text ?? "").Length);

        _transcribing = true;
        SetDictationState(recording: false, working: true);
        _transcribeCts = new CancellationTokenSource();
        try
        {
            var text = await service.TranscribeAsync(wav, settings.Language, _transcribeCts.Token);
            InsertDictatedText(text, caret);
        }
        catch (OperationCanceledException) { }
        catch (SpeechToTextException ex)
        {
            ShowDictationError(ex.Message);
        }
        catch (Exception ex)
        {
            ShowDictationError("Dictation failed: " + ex.Message);
        }
        finally
        {
            _transcribing = false;
            _transcribeCts?.Dispose();
            _transcribeCts = null;
            SetDictationState(recording: false);
            // The button was disabled meanwhile; the shortcut lives on the box.
            InputTextBox.Focus();
        }
    }

    private void InsertDictatedText(string text, int caret)
    {
        text = text.Trim();
        if (text.Length == 0) return;

        var current = InputTextBox.Text ?? "";
        caret = Math.Min(caret, current.Length);

        // Words dictated one after another must not run together.
        var before = caret > 0 && !char.IsWhiteSpace(current[caret - 1]) ? " " : "";
        var insert = before + text;

        InputTextBox.Text = current.Insert(caret, insert);
        InputTextBox.CaretIndex = caret + insert.Length;
        InputTextBox.Focus();
    }

    private void SetDictationState(bool recording, bool working = false)
    {
        // Room for the microphone alone at rest; the level bars need more while recording.
        InputTextBox.Padding = new Thickness(8, 6, recording ? 84 : 44, 6);
        if (recording)
        {
            DictationGlyph.Foreground = Brushes.Red;
            StartMeter();
        }
        else
        {
            StopMeter();
            DictationGlyph.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
                Microsoft.VisualStudio.Shell.VsBrushes.WindowTextKey);
        }

        _dictationRecording = recording;
        _dictationWorking = working;
        RefreshDictationTooltip();
        UpdateStopHint();
        DictationButton.IsEnabled = !working;
    }

    // ------------------------------------------------------------------
    // Shortcut, tooltip and the "how to stop" hint
    // ------------------------------------------------------------------

    private bool _dictationRecording;
    private bool _dictationWorking;
    private string? _shortcutText;
    private DictationShortcut _shortcut = DictationShortcut.Parse(DictationShortcut.Default)!;
    private ToolTip? _stopHint;

    private void InitializeDictationInput()
    {
        // On the control, not the box: the shortcut works wherever the focus is in this window.
        PreviewKeyDown += OnDictationKeyDown;

        // The scrollbar of a long prompt sits at the right edge; the microphone moves left of it.
        InputTextBox.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnInputScrollChanged));

        // Options can change the shortcut at any time; the tooltip is refreshed when the pointer arrives.
        DictationButton.MouseEnter += (_, _) => RefreshDictationTooltip();

        // Another tab covers the chat: the hint and the bars go with it, so the
        // microphone would stay on with nothing showing it. The recording ends
        // and its text goes into this chat's box, as if stopped by hand.
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible && _recorder is { IsRecording: true }) FinishDictation();
            else UpdateStopHint();
        };
    }

    private void OnInputScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer sv) return;
        var bar = sv.ComputedVerticalScrollBarVisibility == Visibility.Visible
            ? SystemParameters.VerticalScrollBarWidth
            : 0;
        DictationOverlay.Margin = new Thickness(0, 0, 6 + bar, 0);
    }

    /// <summary>The configured shortcut, or Ctrl+Shift+M when the text in Options is not one.</summary>
    private DictationShortcut CurrentShortcut()
    {
        var text = VsAgenticPackage.GetDictationShortcutText();
        if (!string.Equals(text, _shortcutText, StringComparison.Ordinal))
        {
            _shortcutText = text;
            var parsed = DictationShortcut.Parse(text);
            // A closing key WPF has no name for can never be pressed.
            if (parsed?.Key is { } name && !(Enum.TryParse(name, out Key k) && Enum.IsDefined(typeof(Key), k)))
                parsed = null;

            _shortcut = parsed ?? DictationShortcut.Parse(DictationShortcut.Default)!;
        }
        return _shortcut;
    }

    private void OnDictationKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat) return;

        var pressed = e.Key == Key.System ? e.SystemKey
            : e.Key == Key.ImeProcessed ? e.ImeProcessedKey
            : e.Key;
        if (!ShortcutMatches(CurrentShortcut(), pressed)) return;

        e.Handled = true;
        ToggleDictation();
    }

    private bool ShortcutMatches(DictationShortcut s, Key pressed)
    {
        var modifiers = Keyboard.Modifiers;
        return s.Matches(
            (modifiers & ModifierKeys.Control) != 0,
            (modifiers & ModifierKeys.Shift) != 0,
            (modifiers & ModifierKeys.Alt) != 0,
            name => Enum.TryParse(name, out Key key) && Keyboard.IsKeyDown(key),
            // Values, not names: Enter and Return are one key.
            name => Enum.TryParse(name, out Key key) && pressed == key);
    }

    private void RefreshDictationTooltip()
    {
        var keys = CurrentShortcut().Display;
        DictationButton.ToolTip = _dictationRecording ? $"Stop and insert the text ({keys})"
            : _dictationWorking ? "Turning the recording into text…"
            : $"Dictate ({keys})";
    }

    // While recording, a note above the button says how to end it, so nobody
    // has to remember the shortcut or find out that a second click stops.
    private void UpdateStopHint()
    {
        var show = _dictationRecording && IsVisible;
        if (!show)
        {
            if (_stopHint is not null) _stopHint.IsOpen = false;
            return;
        }

        _stopHint ??= new ToolTip
        {
            PlacementTarget = DictationButton,
            Placement = PlacementMode.Top,
            HorizontalOffset = 0,
        };
        _stopHint.Content = $"Recording. Press {CurrentShortcut().Display} or click the microphone to stop.";
        _stopHint.IsOpen = true;
    }

    private void OfferMicrophoneSettings(string problem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var answer = VsShellUtilities.ShowMessageBox(
            ServiceProvider.GlobalProvider,
            problem + "\n\n" +
            "In Settings > Privacy & security > Microphone, \"Microphone access\" and " +
            "\"Let desktop apps access your microphone\" must be on.\n\nOpen the microphone settings?",
            "Dictation",
            OLEMSGICON.OLEMSGICON_WARNING,
            OLEMSGBUTTON.OLEMSGBUTTON_YESNO,
            OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        if (answer != 6 /* IDYES */) return;

        try { System.Diagnostics.Process.Start("ms-settings:privacy-microphone"); }
        catch (Exception ex) { ShowDictationError("The settings could not be opened: " + ex.Message); }
    }

    private void ShowDictationError(string message)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        VsShellUtilities.ShowMessageBox(
            ServiceProvider.GlobalProvider,
            message,
            "Dictation",
            OLEMSGICON.OLEMSGICON_WARNING,
            OLEMSGBUTTON.OLEMSGBUTTON_OK,
            OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
    }
}
